using Rusty.Engine;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine.Debugging;
using Rusty.Engine.Interaction;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Chemistry;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Audio;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.Horizon;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Options;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Quests;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.Towns;
using RustyWorlds.Developing;
using RustyWorlds.Handling;
using RustyWorlds.Holding;
using RustyWorlds.Moving;
using WorldsMenuDebugModule = RustyWorlds.Developing.MenuDebugModule;

namespace CraftSurvive.Game;

/// <summary>
/// The intentionally small product root. Gameplay domains join here while the
/// installed SDK supplies the generated CoreCLR and fidelity compositions.
/// </summary>
public sealed partial class CraftSurviveProduct : IEngineProduct, IDebugCommandModuleSource
{
    private readonly List<InteractionCandidate> aimCandidates = [];

    private readonly IEngineContext engine;
    private readonly ProductCreateContext context;
    private readonly WorldCatalog worlds;
    /// <summary>The world map (#9436, #9946), built when it first opens and kept for this world.</summary>
    private WorldMapVoxelView? mapView;
    /// <summary>The map's ground style (#9464), and one requested for the next update.</summary>
    private MapSurfaceStyle mapStyle = MapSurfaceStyle.Painted;
    private MapSurfaceStyle? requestedMapStyle;
    private bool mapOpen;
    /// <summary>Maximum wall-clock seconds to hold the map-close cover waiting for the destination weather map before revealing anyway.</summary>
    private const double WeatherRevealTimeoutSeconds = 3d;
    /// <summary>True after closing the map while the destination camera drives the Engine weather worker to draw the new map (#12358 R12358-1).</summary>
    private bool awaitingWeatherReveal;
    private double weatherRevealWaitSeconds;
    /// <summary>Optional UI-owned screen focus owner (e.g. radial or journal overlay) held while that overlay is open (#13264).</summary>
    private string? explicitScreenFocusOwner;

    /// <summary>
    /// Whether the world's owners exist. A fresh store boots before its first world has been
    /// simulated; until an update admits that world, no terrain, player or gameplay state exists.
    /// </summary>
    private bool worldBuilt;
    private string worldMessage = "";
    private ProductLifecycleState lifecycle = ProductLifecycleState.Created;

    /// <summary>The one world-to-local conversion; the player commits rebases through it.</summary>
    private WorldFrame frame = new();

    /// <summary>The product's one persistence store and one UI stream, shared by the owners that use them.</summary>
    private readonly ProductStore store;
    private readonly ProductUiPublisher ui;

    /// <summary>Wandering's options on the Engine's PlayerOptions (#12646); persisted by the Engine per install.</summary>
    private readonly WanderingOptions options;
    /// <summary>Product-owned PlayerInputState declared at startup so the Controls tab shows every binding even on the Title Screen before a world is created (#12646).</summary>
    private readonly PlayerInputState playerInput;
    private ulong appliedOptionsRevision = ulong.MaxValue;
    private TerrainWorld terrain = null!;
    private PlayerController player = null!;
    private DayNightSky sky = null!;

    /// <summary>The world's time and difficulty: survival and encounters read them, the sky shows them.</summary>
    private WorldConditionsModule conditions = null!;

    /// <summary>The player's hunger and air, which give and take health through the player's vitals.</summary>
    private SurvivalModule survival = null!;
    private WeatherModule weather = null!;
    /// <summary>The snow lying on the ground (#10068).</summary>
    private SnowModule snow = null!;
    /// <summary>Breath and frost in the cold (#10068).</summary>
    private ColdModule cold = null!;
    /// <summary>Heat, moisture, smoke and fuel in the cells around the player: grass fire and the weather acting on it (#10293).</summary>
    private ChemistryModule chemistry = null!;
    /// <summary>Indoor house and cave smoke on <c>engine.VoxelPlace</c> + <c>engine.Smoke</c> (#12339).</summary>
    private IndoorSmokeModule indoorSmoke = null!;
    /// <summary>Black-powder smoke, flashes, sparks, indoor routing, sight blocking, and cloud persistence (#12436).</summary>
    private PowderSmokeModule powderSmoke = null!;
    private BallisticsModule ballistics = null!;
    private ChemistryCasting casting = null!;
    /// <summary>Shared projected decal atlas used by dungeon marks, grass fire scorches, and cast marks.</summary>
    private SharedDecalAtlas decalAtlas = null!;
    /// <summary>Footprints and ground marks in pixel steps (#10068, #12498).</summary>
    private SnowTracks tracks = null!;

    /// <summary>The rivers' stage from the weather and the seasons (#9878): fords, ice and dry beds.</summary>
    private Modules.Water.RiverStageModule riverStage = null!;

    /// <summary>Shared autosave scheduler over <see cref="RustyWorlds.Saving.Autosave"/> (docs/saving.md, #12510).</summary>
    private readonly Meddling meddling = new();
    private ExpeditionAutosave? autosave;

    /// <summary>What the expedition owns: the pack, the gear worn, the goods on the sled, and survival tracks (#12503, #12510).</summary>
    private Holdings holdings = null!;
    /// <summary>Event-driven frontier asks over <see cref="RustyWorlds.Questing.Quests"/> and <see cref="RustyWorlds.Time.Clock"/> (#13247).</summary>
    private QuestsModule quests = null!;
    /// <summary>Shared Rusty Worlds Goods &amp; Trade: pricing, frontier coins, shop counters, daily restock flows, and ownership (#13113).</summary>
    private Modules.Trading.WanderingTradeModule trade = null!;
    /// <summary>What the player does with what they carry: drops and caches in, crafting and use out.</summary>
    private InventoryModule inventory = null!;
    private HomeMarkerStore home = null!;
    private TravelEncounterStore encounter = null!;

    /// <summary>Going into dungeons and coming out: each its own finite space, loaded whole.</summary>
    private DungeonModule dungeons = null!;
    /// <summary>The player's mist-sump guideline (#10173): Verlet rope physics, visuals, fray, and fade-ribbon defense.</summary>
    private GuidelineModule guideline = null!;
    /// <summary>First-person melee combat, headless Parahuman held-weapon arms, and debug-room console buttons.</summary>
    private CombatModule combat = null!;
    private readonly EntityStoreDebugModule entityDebug = new();
    private readonly Overlays debugOverlays;
    private readonly Timings updateTimings;
    private readonly ObserverCamera observerCamera;
    private readonly SimulationTimeControl simulationTime = new();
    private readonly CraftDebugModule productDebug;
    private Modules.Actors.GameActors actors = null!;
    private Modules.Places.WorldLocations? worldLocations;
    private CreatureModule creatures = null!;
    private Modules.Wildlife.WildlifeModule wildlife = null!;
    private Modules.Birds.BirdModule birds = null!;
    private Modules.Birds.PartyModule parties = null!;
    private readonly CreatureDebugModule creatureDebug;
    private DiscoveryModule discovery = null!;
    private BlastModule blast = null!;
    private BuildModule build = null!;
    private BlockEntityStore entityStore = null!;

    /// <summary>Building with pieces (#9729): what stands, its save, its drawing and its collision.</summary>
    private BuildPieceModule pieces = null!;

    /// <summary>Shared shut-door barriers and character obstacles over <see cref="RustyWorlds.Walking.Barriers"/> (#13108).</summary>
    private WorldBarriers worldBarriers = null!;

    /// <summary>Shared Rusty Worlds Noticing owner: unified sight, hearing, suspicion, traces, and witness knowledge (#13112).</summary>
    private Modules.Noticing.WanderingNoticingModule? noticing;

    /// <summary>Unified interactive world things: swinging doors, one-way gates, partial caches, ground drop bags, and <c>E</c> prompts (#13108).</summary>
    private WorldThingsModule worldThings = null!;
    private TowerGates towerGates = null!;
    private readonly List<DynamicWorldThing> dynamicWorldThings = [];

    /// <summary>The light placed lamps give, from a pool of Engine lights.</summary>
    private LampLights lamps = null!;

    /// <summary>The cues gameplay raises each update, and the one owner that plays them and the ambience.</summary>
    private Cues cues = new();
    private FeedbackModule feedback = null!;
    private readonly MusicSystem music;
    private readonly List<PoiSite> musicPois = [];

    /// <summary>The player-facing UI's action claims, turned into blast and build requests.</summary>
    private PlayerActionModule actions = null!;

    /// <summary>Shared Rusty Worlds Pack &amp; Hotbar screen controller (#13110).</summary>
    private WanderingPackScreen packScreen = null!;

    /// <summary>Shared Rusty Worlds TextLog + WordsPage incremental text history (#13195).</summary>
    private WanderingWordsLog? wordsLog;

    /// <summary>Shared Rusty Worlds TalkView + TalkPage adapter over town conversations (#13195).</summary>
    private WanderingTownTalk? townTalk;

    /// <summary>The map on the skyline (#9779), in the Engine's backdrop.</summary>
    private HorizonBackdrop horizon = null!;

    /// <summary>The creature style test (#10568): a test aid placed only by live debug.</summary>
    private CreatureStyleTest creatureStyle = null!;
    private PlaceStudyTest placeStudy = null!;

    /// <summary>One owner for block entities: placed by building, swept by every clearing edit.</summary>
    private BlockEntityIndex entities = new();

    /// <summary>
    /// The gameplay modules the player's update feeds, in the order they run: each reads what
    /// the ones before it decided this update. Split into simulation (driven through
    /// <see cref="SimulationTickDriver"/>), interaction (skipped while paused), and presentation
    /// (kept live while paused so observer camera and overlays stay responsive).
    /// </summary>
    private IProductModule[] simulationModules = null!;
    private IProductModule[] interactionModules = null!;
    private IProductModule[] presentationModules = null!;
    private IProductModule[] gameplay = null!;
    private SimulationTickDriver? simulationDriver;

    public CraftSurviveProduct(ProductCreateContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        this.context = context;
        engine = context.Engine;
        debugOverlays = new Overlays(engine.Graphics);
        updateTimings = new Timings(CurrentTimingWhere);
        observerCamera = new ObserverCamera(engine, world => frame.ToLocal(world));
        store = new ProductStore(context.Engine);
        ui = new ProductUiPublisher(context.Engine);
        townContent = TownContent.Read(context.Content);
        townCulture = ReadTownCulture(context.Content);
        fittedFrames = new(() => Modules.People.FittedFrame.Read(
            context.Content.ReadText(Modules.People.FittedWardrobe.Catalog),
            context.Content.ReadText(Modules.People.FittedWardrobe.Bodies)));
        peopleCatalog = Modules.People.PeopleCatalog.Read(context.Content, townCulture);
        town = new TownModule(engine, townContent, ui.PublishTown);
        town.ExtraTopics = (site, service) => worldBuilt ? quests.BuildTownTopics(site, service) : [];
        town.OnOpened += (site, service, speaker) => { if (worldBuilt) quests.OnTownTalkOpened(site, service, speaker); };
        town.OnClosed += () => { if (worldBuilt) quests.OnTownTalkClosed(); };
        townCollision = new TownCollision(context.Content);
        music = new MusicSystem(engine, context.Content);
        options = new WanderingOptions(context.Engine);
        playerInput = new PlayerInputState(context.Engine);
        worlds = new WorldCatalog(engine, store);
        if (worlds.HasWorld) CreateWorld();
        creatureDebug = new CreatureDebugModule(() => Owner(creatures));
        entityDebug.RegisterProjection(PlayerController.RuntimeComponent,
            static (in PlayerRuntimeComponent state) => FormattableString.Invariant(
                $"position={state.X:F3},{state.Y:F3},{state.Z:F3};yaw={state.YawDegrees:F2};pitch={state.PitchDegrees:F2};grounded={state.Grounded};crouched={state.Crouched}"));
        productDebug = new CraftDebugModule(() => Owner(player), () => Owner(combat).StrikeNearest(), () => Owner(terrain), context.Debugging, line => Owner(actions).ExecuteWords(line));
    }

    /// <summary>Something solid within this far over the player's head shelters them from the weather (#9741).</summary>
    private const double ShelterReachMetres = 30;
    /// <summary>The recipe's continuous height is a voxel's base; the ground drawn is its top face, a metre up.</summary>
    private const double GroundTopFace = 1.0;

    private void CreateWorld()
    {
        // Living world-space particles move with the frame when the origin rebases; backdrop particles stay put (#12604).
        frame.Rebased += ShiftParticles;
        frame.Rebased += ShiftPeoplePresenceOrigin;
        frame.Committed += OnPeoplePresenceOriginCommitted;
        terrain = new TerrainWorld(context.Engine, context.Content, worlds.Current.Map.Configuration, frame, store, ui, worlds.Current.Map,
            TownPlanner.Laid(townContent));
        terrain.Edited += entities.ApplyTerrainEdits;
        // How its towns have changed (#11407), taken up before any town is stood.
        townDevelopment = new TownDevelopmentStore(context.Engine, store, terrain.SaveIdentity, townContent);
        townDevelopment.Start();
        // A continent's expedition starts at its sea port (#9895); a world without one at the spawn column.
        LocateTowns();
        worldNotables = null;
        System.Numerics.Vector2 start = StartColumn();
        player = new PlayerController(context.Engine, terrain, frame, store, ui, cues, start, playerInput);
        pieces = new BuildPieceModule(context.Engine, context.Content, store, terrain, frame, cues);
        player.Pieces = pieces;
        worldBarriers = new WorldBarriers(context.Engine.Spatial, () => player.Session, () => terrain.Session, context.Engine.Audio);
        player.RecoveryBarriers = () => worldBarriers.Current;
        BindBounds();
        sky = new DayNightSky(context.Engine, () => frame.ToLocal(player.WorldEyePosition), () => terrain.ActiveSession);
        conditions = new WorldConditionsModule(context.Engine, store, terrain.SaveIdentity, sky, () => player.HeadSubmerged, ui, () => player.HeadInNativeOcean);
        Func<double> weatherHoursPerSecond = () => OnTitle || paused || mapOpen || awaitingWeatherReveal || town.Open || simulationTime.Paused
            ? 0d
            : (24d / WorldClock.DaySeconds) * simulationTime.Scale;
        weather = new WeatherModule(context.Engine, worlds.Current.Map, sky, () => conditions.Time,
            weatherHoursPerSecond,
            () => player.WorldPosition,
            () => !player.InSeparateSpace && !player.HeadSubmerged,
            () => terrain.CoveredAbove(frame.ToLocal(player.WorldEyePosition), ShelterReachMetres),
            () => terrain.ActiveSession);
        conditions.ClockJumped += () =>
        {
            if (!mapOpen) weather.PrepareForJump();
            trade?.SettleFlows((conditions.Time.Day + conditions.Time.DayFraction) * 24d);
            noticing?.OnClockJumped((conditions.Time.Day + conditions.Time.DayFraction) * WorldClock.DaySeconds);
            quests?.SyncClockJump(conditions.Time.Seconds);
        };
        snow = new SnowModule(context.Engine, store, terrain.SaveIdentity, weather.Field, () => weather.Hours, () => player.WorldPosition,
            () => weather.Here, depth =>
            {
                terrain.SetSnow((float)depth);
                sky.Snow(SnowModule.CoverOf(depth));
            },
            weather.SnowRainShareAt);
        riverStage = new Modules.Water.RiverStageModule(worlds.Current.Map, () => weather.Hours, terrain.RefreshWater,
            new Modules.Water.RiverStageStore(context.Engine, store, terrain.SaveIdentity));
        terrain.Water.Stages = riverStage;
        // The walking session as a space creatures live in (#10876): the overworld and its caves, live while the player walks it.
        Modules.Creatures.WalkingCreatureSpace walking = new(terrain, frame, () => !player.InSeparateSpace);
        // Everyone who can be hurt or lost (#12607): who is here, what has happened to them, and what a kill pays.
        actors = new Modules.Actors.GameActors(context.Engine, store, terrain.SaveIdentity, player, walking, () => conditions.Time);
        player.RecoveryPlaces = actors;
        creatures = new CreatureModule(context.Engine, actors, terrain, player, walking, () => conditions.IsNight, cues);
        wildlife = new Modules.Wildlife.WildlifeModule(context.Engine, context.Content, actors, terrain, player, frame, walking, () => conditions.Time, cues);
        birds = new Modules.Birds.BirdModule(context.Engine, context.Content, terrain, player, frame, () => conditions.Time);
        parties = new Modules.Birds.PartyModule(context.Engine, context.Content, terrain, player, frame, () => conditions.Time);
        player.Barriers = creatures.Barriers;
        creatures.ExtraSightColliders = worldBarriers.ShutCollidersFor;
        creatures.ExtraDoorObstacles = worldBarriers.ObstaclesFor;
        creatures.ExtraDoorClosures = worldBarriers.ClosedCellsFor;
        creatures.ExtraDoorRevision = () => worldBarriers.Revision;
        wildlife.ExtraWallColliders = worldBarriers.ShutCollidersFor;
        wildlife.Seals = creatures.SealFacts;
        creatures.Wildlife = wildlife;
        wildlife.HunterNear = creatures.AdmitHunter;
        wildlife.Hunters = creatures.HunterFacts;
        wildlife.HomeRouting = creatures.HomeRouting;
        holdings = new Holdings(context.Engine, store, terrain.SaveIdentity);
        holdings.Provenance.PlaceNameResolver = ResolveProvenancePlaceName;
        trade = new Modules.Trading.WanderingTradeModule(
            context.Engine,
            store,
            terrain.SaveIdentity,
            holdings,
            () => (conditions.Time.Day + conditions.Time.DayFraction) * 24d);
        quests = new QuestsModule(
            context.Engine,
            store,
            terrain.SaveIdentity,
            holdings,
            () => conditions.Time.Seconds,
            ui)
        {
            Trade = trade,
            ResolveFrontierRoute = ResolveFrontierQuestRoute,
            ResolveKeeperName = ResolveQuestKeeperName,
            ResolveAskerHolder = ResolveQuestAskerHolder,
            OnStateChanged = () => autosave?.Ask(ExpeditionAutosave.Town),
        };
        survival = new SurvivalModule(holdings, player, conditions, ui,
            () => creatures.NearestAwakeHostileMetres(player.WorldFeetPosition), () => weather.Exposure, () => weather.Here.Dominant?.Front.Kind.Name ?? "",
            actors, context.Engine, store, terrain.SaveIdentity);
        survival.Slept += hours =>
        {
            party?.Rest(hours);
            expeditionRoads?.Rest(hours, conditions.Time.Seconds);
            quests?.SyncClockJump(conditions.Time.Seconds);
        };
        discovery = new DiscoveryModule(context.Engine, terrain, player, store, ui);
        home = new HomeMarkerStore(context.Engine, store, terrain.SaveIdentity, start);
        encounter = new TravelEncounterStore(context.Engine, store, terrain.SaveIdentity);
        sled = new SledStore(context.Engine, context.Content, store, terrain.SaveIdentity, start);
        boat = new BoatStore(context.Engine, context.Content, store, terrain.SaveIdentity, frame, terrain.Water, terrain.WaveState);
        player.Carrier = boat;
        blast = new BlastModule(terrain, frame, entities, cues);
        blast.ChargeAdmitted += (centre, radius) => pieces.Blast(centre, radius);
        build = new BuildModule(terrain, entities, player.Occupies);
        entityStore = new BlockEntityStore(context.Engine, store, terrain, entities);
        lamps = new LampLights(context.Engine, entities, player, frame);
        inventory = new InventoryModule(holdings, terrain.SaveIdentity.Seed, player, discovery, survival, ui, cues);
        dungeons = new DungeonModule(context.Engine, terrain, player, conditions, sky, ui);
        // An assisted hold (craft.tower, craft.cave.resume) waits on the walking update: it says so while that rests (#11291).
        dungeons.WalkingRests = WalkingRests;
        // An ancient tower's gate (#11260) and Ancient masonry hardness (#11289): tower walls, ruin stone, and sealed
        // gate shells carry unbreakable hardness; from inside a tower with an underway, its gate opens cleanly through
        // WorldThingsModule as one unified transition (leaf swing, shell clear, barrier, and saved state, R13108-7).
        towerGates = new TowerGates(() => terrain.Recipe.Underground, () => player.WorldFeetPosition);
        terrain.Unyielding = towerGates.Unyielding;
        terrain.MaterialHardnessOverride = (cell, slot) => towerGates.HardnessOverride(cell, slot, terrain.Recipe.Caves);
        worldThings = new WorldThingsModule(
            context.Engine,
            store,
            terrain.SaveIdentity,
            holdings,
            worldBarriers,
            frame,
            (x, z) => terrain.GroundAt(x, z),
            () => player.InSeparateSpace,
            onInventoryMutated: () =>
            {
                inventory.RefreshAfterExternalTransfer();
                quests?.NotifyItemMoved();
                autosave?.Ask(ExpeditionAutosave.Provisions);
            },
            onNotice: notice => player.PublishNotice(notice),
            onTowerGateOpened: placed =>
            {
                IReadOnlyList<TerrainVoxelEdit> gateEdits = towerGates.GateOpenEdits(placed);
                if (gateEdits.Count > 0 && towerGates.IsShellClosed(placed, terrain.MaterialAt))
                {
                    terrain.OpenGateShell(gateEdits);
                    cues.Raise(Cue.Portal);
                }
            })
        {
            OnRefused = _ => cues.Raise(Cue.Refused),
            LiveOccupants = GatherDoorwayOccupants,
        };
        inventory.OnDropToWorld = (item, count) =>
        {
            worldThings.DropToGround(player.WorldFeetPosition, player.YawRadians, player.AimForward, item, count);
            quests?.NotifyItemMoved();
            autosave?.Ask(ExpeditionAutosave.Provisions);
            return true;
        };
        inventory.OnDropSlotToWorld = (slot, item, count) =>
        {
            bool dropped = !string.IsNullOrEmpty(worldThings.DropFromPackSlot(player.WorldFeetPosition, player.YawRadians, player.AimForward, slot, item, count));
            if (dropped)
            {
                quests?.NotifyItemMoved();
                autosave?.Ask(ExpeditionAutosave.Provisions);
            }
            return dropped;
        };
        inventory.OnInventoryMutated += () => quests?.NotifyItemMoved();
        quests.OnInventoryMutated = () =>
        {
            inventory.RefreshAfterExternalTransfer();
            autosave?.Ask(ExpeditionAutosave.Provisions);
        };
        inventory.OnPoiCacheDiscovered = (site, cache) =>
        {
            PartialTransferOutcome outcome = worldThings.ReceivePoiCache(site, cache);
            autosave?.Ask(ExpeditionAutosave.Provisions);
            return outcome.Summary;
        };
        frame.Rebased += OnWorldThingsRebased;
        frame.Committed += OnWorldThingsOriginCommitted;
        player.OnInputCleared += OnPlayerInputClearedForThings;
        player.UseGateHandler = null;
        player.ExternalFooting = (feet, inSeparateSpace) => PlayerFooting.FromWalkingExternal(
            dungeons.FootingAt(feet, inSeparateSpace),
            inSeparateSpace,
            weather.GroundWetness,
            weather.FrozenPuddleShare,
            weather.Exposure.Sheltered,
            chemistry.PlayerGroundMoisture);
        player.ExternalSnowShare = world =>
        {
            Modules.Weather.EnvironmentChannels local = weather.LocalChannelsAt(world.X, world.Z);
            return (float)(local.Cold * Math.Clamp(local.Precipitation, 0d, 1d));
        };
        // The caves under the world hold their own animals (#10876): wildlife places them from what each cave offers.
        wildlife.CavesNear = dungeons.CaveSitesNear;
        // Their ruins' doorways are what a mender there seals (#11097).
        walking.CaveDoorways = dungeons.CaveDoorwaysNear;
        // What moves through a sump's mist stirs it (#10989): the dungeon's creatures near the player.
        dungeons.MistMovers = () => creatures.AwakeWithin(player.WorldFeetPosition, Modules.Dungeons.MistEddies.StirWithinMetres);
        // Along their bodies they part it, head to tail (#10993).
        dungeons.MistBodies = () => creatures.BodyPointsWithin(player.WorldFeetPosition, Modules.Dungeons.MistEddies.StirWithinMetres);
        // A fog foe swims within its sump's mist and never leaves it (#10985), in caves or in a mist debug room (#10173).
        Func<System.Numerics.Vector3, bool> inAnyMist = point =>
            player.ActiveDebugRoom is DebugRoomSession mistRoom ? mistRoom.InMist(point) : dungeons.InSumpMist(point);
        creatures.InMist = inAnyMist;
        // A cave regenerated afresh for a test (#10924) forgets its animals: hunters first, then their records.
        dungeons.ForgetCaveAnimals = key =>
        {
            creatures.Restart();
            wildlife.ForgetCave(key);
        };
        // A loaded dungeon or active debug room is a separate space that creatures can live in (#10876, #10173).
        actors.SeparateSpace = () => player.ActiveDebugRoom?.CreatureSpace ?? dungeons.CreatureSpace;
        // The mist-sump guideline (#10173): fade-ribbons target exposed mist line segments and gnaw them.
        guideline = new GuidelineModule(context.Engine, player, frame, cues, inAnyMist);
        player.GuidelineHud = () => guideline.HudSummary;
        creatures.SelectLineTarget = guideline.SelectAttackTarget;
        creatures.GnawLine = guideline.ApplyGnaw;
        // First-person melee combat (shared RustyWorlds Strikes/Guard/HitSteps/Pressure/MeleeCircle/StrikeLog, #13109),
        // headless Parahuman FPS arms, firearm armory, #12145 physical ballistics, and interactive debug-room buttons.
        WanderingFighting fighting = new(
            ledger: actors.Ledger,
            getRoster: () => worldBuilt && actors.Started ? actors.Roster : null,
            getHarm: () => worldBuilt && actors.Started ? actors.Harm : null,
            getBarriers: () => worldBuilt && actors.Started ? worldBarriers.Current : null,
            nameOfActor: id => id == actors.Player ? "player" : actors.Ledger.OriginOf(id).Name,
            playerId: actors.Player,
            yields: actors.Yields);
        PlayerStrike playerStrike = new(player, terrain.Recipe.Contract.Seed, actors, creatures)
        {
            GatherExtraTargets = blast.GatherPlacedChargeTargets,
        };
        blast.BindFighting(fighting, actors, player, creatures);
        combat = new CombatModule(context.Engine, context.Content, player, creatures,
            playerStrike, frame, cues,
            store, terrain.SaveIdentity,
            fighting)
        {
            ExtraWallColliders = worldBarriers.ShutCollidersFor,
            HasCarriedItem = id =>
                inventory.Equipped().Any(e =>
                    string.Equals(e.Item.Id, id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(e.Item.Gear?.WeaponId, id, StringComparison.OrdinalIgnoreCase))
                || inventory.Held().Any(s =>
                    s.Count > 0
                    && (string.Equals(s.Item.Id, id, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(s.Item.Gear?.WeaponId, id, StringComparison.OrdinalIgnoreCase))),
        };
        ballistics = new BallisticsModule(context.Engine, player, terrain, playerStrike, frame)
        {
            OnActorStruck = combat.RecordBallisticStrike,
            ExtraWallColliders = worldBarriers.ShutCollidersFor,
        };
        combat.Ballistics = ballistics;
        // Sync equipped gear bonuses (armour, guard, weather protection, main-hand weapon) across modules (#11804).
        inventory.EquipmentChanged += totals =>
        {
            player.EquippedArmour = totals.Armour;
            player.EquippedGuardBonus = totals.GuardBonus;
            survival.GearWarmth = totals.Warmth;
            survival.GearWaterproof = totals.Waterproof;
            combat.SyncEquippedWeapon(totals.MainHandWeaponId);
            combat.SyncOffHandItem(inventory.Equipped().Where(e => e.Slot == EquipmentSlot.OffHand).Select(e => e.Item.Id).FirstOrDefault());
        };
        player.InteractButtonHandler = combat.TryPressFocusedButton;
        player.TalkHandler = TalkInTown;
        player.UseDungeonHandler = InvokeDungeonUse;
        player.CombatHud = () => combat.HudSummary;
        player.DebugRoomChanged += OnDebugRoomChanged;
        player.DebugRoomClosing += OnSeparateSpaceClosing;
        // An implement-carrier's crescent drinks the player's lantern (#10966): the creature rules set the dungeon module's drained state.
        creatures.Lantern = dungeons.LanternState;
        player.PrepareUnderground = at => dungeons.PrepareCaveAt(at);
        walkingUpdates.EngineShare = () => terrain.EngineMs + (horizon?.LastEngineMs ?? 0d)
            + System.Diagnostics.Stopwatch.GetElapsedTime(0, EngineClock.Ticks - savesAtBegin).TotalMilliseconds;
        walkingUpdates.Detail = () => string.Join(" ", new[] { terrain.SyncTiming, horizon?.LastTiming ?? "", chemistry is null ? "" : $"chemistry({chemistry.LastTiming})", dungeons?.CaveTiming ?? "", player?.LastTiming ?? "",
            snapshotParts.Count > 0 ? $"snapshotParts({string.Join(" ", snapshotParts)})" : "" }.Where(part => part.Length > 0));
        actions = new PlayerActionModule(player, blast, build, inventory, survival, conditions, dungeons, ui, cues, frame, combat, context.Engine, store, terrain.SaveIdentity);
        worldThings.BindActors(actors);
        worldThings.BindHeldHands(
            combat.Hands,
            item => WeaponCatalog.HeldSpecFor(item, combat.Armory.StockAttachedFor(item ?? string.Empty)),
            () => combat.Fighting.PlayerDoing,
            () => actions.PackUses.IsBusy || blast.HasLitChargeInHand);
        worldThings.BindPlayerHandProvider(BuildPlayerCarryHand);
        worldThings.BindGroundCheck(spot =>
            player.InSeparateSpace
            || terrain.IsResident(new Modules.Terrain.VoxelAddress(
                (long)Math.Floor(spot.Feet.X),
                (long)Math.Floor(spot.Feet.Y),
                (long)Math.Floor(spot.Feet.Z)))
                ? RustyWorlds.Actors.Ground.Ready
                : RustyWorlds.Actors.Ground.Elsewhere);
        worldThings.BindCollisionRevision(() =>
            unchecked((terrain.EditRevision * 0x9E37_79B9_7F4A_7C15UL)
                ^ ((ulong)terrain.StaticCollisionRevision * 0xBF58_476D_1CE4_E5B9UL)
                ^ ((ulong)pieces.Set.Revision * 0x94D0_49BB_1331_11EBUL)
                ^ worldBarriers.Revision));
        worldThings.BindSeparatePlaceName(() => actors.PlayerSpace is { } sp ? actors.PlaceOf(sp) : WorldThingsModule.SeparatePlaceName);
        worldThings.OnCarryImpact += OnWorldCarryImpact;
        combat.CarriedOccupiedHands = () => worldThings.PlayerOccupiedCarryHands;
        actions.BindWorldThings(worldThings);
        holdings.ReservedHotbarSlots = () => inventory.ReservedHotbarSlots?.Invoke();
        trade.OnTradeMutated = () =>
        {
            inventory.RefreshAfterExternalTransfer();
            quests?.NotifyItemMoved();
            autosave?.Ask(ExpeditionAutosave.Provisions);
        };
        playerInput.HoldListActive = () => worldThings.CurrentPrompt is { ShowingList: true };
        player.OnHoldListMove = delta =>
        {
            worldThings.MoveHoldList(delta);
            ui.PublishThingsPrompt(worldThings.CurrentPrompt);
        };
        packScreen = new WanderingPackScreen(
            context.Engine.Spatial,
            () => player.Session,
            holdings,
            inventory,
            actions,
            worldThings,
            isSledNear: () => !player.InSeparateSpace && sled.Sled.Within(PlayerGround),
            playerWorldFeet: () => player.WorldFeetPosition,
            onController: () => playerInput.OnController,
            hotbarKeyLabel: place => playerInput.Controls.Label(WanderingControls.HotbarSlots[place - 1]) is { Length: > 0 } label
                ? label
                : place.ToString(System.Globalization.CultureInfo.InvariantCulture),
            onChanged: () => ui.Publish(),
            trade: trade);
        actions.PackNavHandler = packScreen.HandlePackNav;
        worldThings.OnOpenContainer = containerId =>
        {
            if (packScreen.OpenWorldContainer(containerId) is not null) return false;
            RequestScreenOpen("pack");
            return true;
        };
        ui.BindWorldsPack(packScreen.WritePack, packScreen.WriteHotbar);
        if (wordsLog is null)
            wordsLog = new WanderingWordsLog(ui, town);
        else
            wordsLog.ResetForWorld(town);
        townTalk = new WanderingTownTalk(town, ApplyTownService, TownConditionsNow, () => ui.Publish());
        ui.BindWorldsCommands(values => worldThings.WriteUseMenu(values, keys: UseMenuKeysHelp(), types: !playerInput.OnController));
        ui.BindWorldsTalk(values => townTalk.Write(values, keys: TalkKeysHelp()));
        ui.BindWorldsWords(values => wordsLog.Write(values, hidden: OnTitle));
        player.OnUseKeyCancel = () =>
        {
            actions.Unified.UseKey.LetGo();
            worldThings.LetGo();
            ui.PublishThingsPrompt(worldThings.CurrentPrompt);
        };
        player.OnUseKeyStep = (isDown, elapsed, eyes, forward, gatherOffers) =>
        {
            SyncLiveWorldThings();
            (bool acted, string? outcome) = worldThings.StepUseKey(isDown, elapsed, eyes, forward);
            if (acted && !string.IsNullOrEmpty(outcome))
                player.PublishNotice(outcome);
            ui.PublishThingsPrompt(worldThings.CurrentPrompt);
        };
        player.UseWorldThingHandler = () =>
        {
            SyncLiveWorldThings();
            RustyWorlds.Playing.Gaze gaze = player.LocalGaze;
            (bool handled, string? outcome) = worldThings.UseCurrentFaced(gaze.Eyes, gaze.Forward);
            ui.PublishThingsPrompt(worldThings.CurrentPrompt);
            // Always handle within WorldThingsModule so words `use` never bypasses WorldBarriers to occluded boats/dungeons (R13108-6).
            return (true, handled ? outcome : "Nothing in front of you to use.");
        };
        feedback = new FeedbackModule(cues, new SoundPlayer(context.Engine), new BurstEmitter(context.Engine),
            () => new Surroundings(player.InSeparateSpace, player.HeadSubmerged, WorldClock.Daylight(conditions.Time.DayFraction)),
            player.LocalAhead);

        cold = new ColdModule(context.Engine, snow, frame, () => frame.ToLocal(player.WorldEyePosition), () => player.LocalAhead(1), () => player.Sprinting,
            () => !player.InSeparateSpace && !player.HeadSubmerged && !weather.Exposure.Sheltered,
            () => creatures.AwakeWithin(player.WorldPosition, ColdModule.CreatureBreathMetres), sky.Frost);

        chemistry = new ChemistryModule(context.Engine, context.Content, store, terrain, weather, frame, () => player.WorldPosition,
            () => player.WorldFeetPosition, () => player.AimForward, () => player.InSeparateSpace, ResolveActiveSmokeSpace,
            () => SnowModule.CoverOf(snow.Depth), sky.OutdoorFogVolumes);
        indoorSmoke = new IndoorSmokeModule(context.Engine, terrain, weather, frame, chemistry, ResolveActiveSmokeSpace,
            () => player.WorldEyePosition, () => player.AimForward, sky.SmokeFogVolumes);
        powderSmoke = new PowderSmokeModule(context.Engine, frame, store, terrain.SaveIdentity, indoorSmoke, ResolveActiveSmokeSpace,
            () => player.WorldEyePosition, () => player.WorldFeetPosition, () => player.AimForward,
            (x, z) => terrain.GroundAt(x, z),
            () => creatures.BodyPointsWithin(player.WorldFeetPosition, Modules.Dungeons.MistEddies.StirWithinMetres)
                .Select(p => (p.Key, frame.ToLocal(p.At))));
        combat.PowderSmoke = powderSmoke;
        creatures.FilterSeeingBySmoke = powderSmoke.FilterSeeingBySmoke;
        creatures.SmokeBlocksSight = powderSmoke.BlocksSight;
        noticing = new Modules.Noticing.WanderingNoticingModule(
            barriers: worldBarriers,
            clockSeconds: () => (conditions.Time.Day + conditions.Time.DayFraction) * WorldClock.DaySeconds,
            isOverworld: () => !player.InSeparateSpace,
            isNight: () => conditions.IsNight,
            weatherAir: () => weather.Bridge.CurrentAir,
            worldToLocal: world => player.InSeparateSpace ? world : frame.ToLocal(world),
            localToWorld: local => player.InSeparateSpace ? local : frame.ToWorld(local),
            smokeVisibility: (fromLocal, toLocal) =>
            {
                ActiveSmokeSpace space = ResolveActiveSmokeSpace();
                return powderSmoke.VisibilityAlong(space.Session, space.IsOverworld, fromLocal, toLocal);
            },
            smokeHidesTarget: Modules.Combat.PowderSmokeRules.HidesTarget,
            doorSealedBetween: creatures.IsDoorSealedBetween,
            sideAttitude: (a, b) => actors.Sides.Of(a, b),
            frame: frame,
            engine: context.Engine,
            store: store,
            saveIdentity: terrain.SaveIdentity)
        {
            ReadPlayer = () =>
            {
                System.Numerics.Vector3 worldFeet = player.WorldFeetPosition;
                System.Numerics.Vector3 localFeet = player.InSeparateSpace ? worldFeet : frame.ToLocal(worldFeet);
                float baseLight = conditions.IsNight
                    ? Modules.Noticing.WanderingNoticingIds.NightAmbientLight
                    : (float)Math.Clamp(WorldClock.Daylight(conditions.Time.DayFraction), Modules.Noticing.WanderingNoticingIds.NightAmbientLight, 1d);
                if (dungeons.LanternState.Carried && dungeons.LanternState.Phase != Modules.Dungeons.LanternPhase.Out)
                    baseLight = MathF.Max(baseLight, Modules.Noticing.WanderingNoticingIds.LanternPlayerLight);
                System.Numerics.Vector3 vel = player.Velocity;
                float planarSpeed = MathF.Sqrt((vel.X * vel.X) + (vel.Z * vel.Z));
                return new Modules.Noticing.NoticingPlayerSnapshot(
                    Place: actors.PlayerSpace is { } sp ? actors.PlaceOf(sp) : Modules.Actors.GameActors.Land,
                    LocalFeet: localFeet,
                    WorldFeet: worldFeet,
                    SpeedMetresPerSecond: planarSpeed,
                    Crouched: player.Crouched,
                    Light: baseLight,
                    SporeMarked: player.Hazards.Spores.Marked,
                    InMist: inAnyMist(worldFeet),
                    Hidden: player.Vitals.IsDown || creatures.IsPlayerUnseen);
            },
            GatherCreatures = creatures.GatherNoticingEntries,
            GatherWildlife = wildlife.GatherNoticingEntries,
            GatherPeople = list => townPeople?.GatherNoticingEntries(list, world => player.InSeparateSpace ? world : frame.ToLocal(world)),
            OnCreatureSuspicious = creatures.SuspectFromNoticing,
            OnCreatureAlerted = creatures.AlertFromNoticing,
            OnWildlifeStartled = wildlife.StartleFromNoticing,
            OnPersonFrightened = (shortHex, _, _) => townPeople?.FrightenFromNoticing(shortHex),
            AutosaveManaged = true,
        };
        creatures.Noticing = noticing;
        wildlife.Noticing = noticing;
        quests.BindKnowledge(noticing.Knowledge, () => noticing.MarkUnsaved());
        combat.OnFirearmDischarged = (localPos, worldPos, grams, weaponId) =>
            noticing.ReportGunshot(localPos, worldPos, grams, weaponId);
        trade.OnGoodsStolen = (shopKey, shopLabel, worldPos, itemName, count) =>
            noticing.ReportShopTheft(shopKey, shopLabel, frame.ToLocal(worldPos), worldPos, itemName, count);
        trade.OnShopRestocked = shopKey => noticing.MendShopTraces(shopKey);
        trade.BindWorldPlayer(worldThings.PlayerActor);
        trade.BindGroupMembershipResolver(ResolveTownGroupMembership);
        trade.ResolveOwnerName = ResolveActorOwnerName;
        worldThings.BindWitnessing(noticing);
        worldThings.OnExternalTradeShelfMutated = trade.MarkExternalStockMutated;
        worldThings.OnUseBridgeSettled = () => autosave?.Ask(ExpeditionAutosave.Provisions);
        worldThings.OnWitnessCallout += (_, _, _, line) => player.PublishNotice(line);
        blast.ChargeDetonated += (localPos, radius) =>
        {
            powderSmoke.FireOverworldCharge(localPos, radius);
            noticing.ReportBlast(localPos, frame.ToWorld(localPos), radius);
        };
        dungeons.BlastBeforeCarve += (space, point, normal, radius) =>
            blast.DetonateSeparateSpace(actors.PlaceOf(space), point, normal, radius, actors.Player);
        dungeons.BlastDetonated += (session, pos, radius, voxelSize, bounds) =>
        {
            powderSmoke.FireSeparateSpaceCharge(session, pos, radius, voxelSize, bounds);
            noticing.ReportBlast(pos, pos, radius);
            cues.RaiseAt(Cue.Blast, pos);
        };
        dungeons.SpaceClosing += OnSeparateSpaceClosing;
        casting = new ChemistryCasting(context.Content, chemistry, reach => player.Aim(reach), () => false, ui);

        decalAtlas = new SharedDecalAtlas(context.Engine);
        tracks = new SnowTracks(
            context.Engine,
            frame,
            () => terrain.Session,
            () => terrain.WalkingLayeredMaterial,
            terrain.SurfaceBlockAt,
            snow.Cover,
            () => weather.Hours,
            () => weather.GroundWetness,
            () => weather.IsFreezing,
            () => (player.WorldFeetPosition, player.Grounded, !player.InSeparateSpace && !player.HeadSubmerged && !sky.IsUnderground),
            () => creatures.AwakeWithin(player.WorldPosition, SnowTracks.CreatureMetres));

        // The entity store runs after the edits, so it saves what a charge swept or a build placed this
        // update; feedback runs last, so it presents everything raised this update.
        horizon = new HorizonBackdrop(context.Engine, worlds.Current.Map, () => terrain.Session, () => player.WorldPosition,
            () => player.ViewCamera, () => !player.InSeparateSpace && terrain.Caves.Below < TerrainWorld.FarReachesHiddenBelow,
            () => terrain.ViewDistanceChunks * (double)FarField.ChunkMetres, sky.Horizon, () => terrain.Caves.HoldsSurface)
        {
            Weather = new HorizonWeather(context.Engine, worlds.Current.Map, weather.Field, () => weather.Hours, () => player.WorldPosition)
            {
                Daylight = () => double.IsNaN(sky.Daylight) ? 1 : sky.Daylight,
                ToLocal = frame.ToLocal,
                HoursPerSecond = weatherHoursPerSecond,
                GlassStormRegions = sky.SetGlassStorms,
            },
            Landmarks = new HorizonLandmarks(context.Engine, context.Content, KnownPlacesNow, () => player.WorldPosition,
                (x, z) => terrain.Recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)) + GroundTopFace,
                frame.ToLocal, () => terrain.NearEdgeMetres)
            {
                Daylight = () => double.IsNaN(sky.Daylight) ? 1 : sky.Daylight,
                PlaceStands = at => terrain.PlaceStands(at),
            },
        };
        simulationModules = [conditions, actors, weather, snow, riverStage, dungeons, guideline, combat, ballistics, powderSmoke, survival, noticing, quests, creatures, wildlife, birds, parties, chemistry, indoorSmoke];
        interactionModules = [discovery, inventory, trade, blast, build, pieces, entityStore, lamps, casting, worldThings];
        presentationModules = [feedback, cold, tracks, horizon];
        gameplay = [.. simulationModules, .. interactionModules, .. presentationModules];
        simulationDriver = new SimulationTickDriver(
            simulationTime,
            store,
            simulationModules,
            StepTownPeopleSim,
            (module, elapsedMs) =>
            {
                if (elapsedMs >= SlowModuleMs)
                    walkingUpdates.Mark(module.GetType().Name);
            });
        simulationDriver.SyncSavePolicy();
        CreateTowns();
        creatureStyle = new CreatureStyleTest(context.Engine, context.Content, frame, (x, z) => terrain.GroundAt(x, z), () => player.WorldFeetPosition);
        placeStudy = new PlaceStudyTest(context.Engine, context.Content, frame, (x, z) => terrain.GroundAt(x, z), () => player.WorldFeetPosition, terrain.Moss);
        actions.ChooseOption = ChooseOption;
        actions.Talk = TalkInTown;
        actions.Casting = casting;
        actions.OpenRadial = RequestRadialOpen;
        actions.OpenScreen = RequestScreenOpen;
        actions.IsPaused = () => paused;
        actions.IsHardHeld = () => OnTitle || town.Open || mapOpen || awaitingWeatherReveal || simulationTime.Paused;
        player.WeaponReadyReader = () => combat.WeaponReady;
        player.BuildingToolHeldReader = () => combat.HasBuildToolInHand;
        player.FirearmHeldReader = () => combat.HasFirearmInHand;
        player.GatherAimCandidates = GatherAimCandidates;
        player.OnPauseRequested = () => SetPaused(true);
        meddling.Begin();
        autosave = CreateExpeditionAutosave();
        player.AutosaveManaged = true;
        survival.AutosaveManaged = true;
        inventory.AutosaveManaged = true;
        conditions.AutosaveManaged = true;
        actors.AutosaveManaged = true;
        inventory.OnProvisionsChanged = () => autosave?.Ask(ExpeditionAutosave.Provisions);
        worldBuilt = true;
        ApplyOptions();
        // Registering again replaces the earlier store (rusty-engine #9868): last write wins.
        entityDebug.RegisterStore("craft", player.EntityStore);
        entityDebug.RegisterStore("actors", actors.EntityStore);
        terrain.SetSchematicClutterHidden(observerCamera.Schematic);
        weather.SetDiagnosticOverride(simulationTime.WeatherOverrideChannels);
        RegisterWorldDebugOverlays();
    }

    private void RunTimedModule(IProductModule module, ProductStep step)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        module.Update(step);
        if (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= SlowModuleMs)
        {
            walkingUpdates.Mark(module.GetType().Name);
        }
    }

    private ExpeditionAutosave CreateExpeditionAutosave()
    {
        ExpeditionAutosave scheduler = new(
            isDiagnosticSuppressed: () => store.DiagnosticSavesSuppressed,
            writeAll: FlushExpeditionSaves,
            onFailureNotice: notice =>
            {
                worldMessage = notice;
                PublishWorld();
            },
            meddling: meddling);
        scheduler.NotWhile(ExpeditionAutosave.BadFall, () => !player.Grounded && !player.InWater && !player.ClimbState.Held && !player.Aboard);
        scheduler.NotWhile(ExpeditionAutosave.BadBlow, () => combat.IsSwinging);
        scheduler.NotWhile(ExpeditionAutosave.BadShot, () => ballistics.HasActiveShots || blast.LitCount > 0);
        scheduler.NotWhile(ExpeditionAutosave.BadUsing, () => actions.PackUses.IsBusy);
        scheduler.NotWhile(ExpeditionAutosave.BadFight, () => StillAfterPlayer || creatures.NearestAwakeHostileMetres(player.WorldFeetPosition) < SurvivalRules.RestSafetyMetres);
        scheduler.NotWhile(ExpeditionAutosave.BadConversation, () => town.Open);
        scheduler.NotWhile(ExpeditionAutosave.BadLoading, () => worlds.Preparing || awaitingWeatherReveal || expeditionRoads?.HoldsLoading == true);
        scheduler.NotWhile(ExpeditionAutosave.BadHoursPassing, () => party?.State == Modules.Travel.TravelState.Travelling || expeditionRoads?.IsTravelMoving == true);
        scheduler.NotWhile(ExpeditionAutosave.BadDefeated, () => player.Vitals.IsDown);
        return scheduler;
    }

    /// <summary>
    /// Writes all autosave-coordinated expedition state at a good moment: pack, worn gear, sled goods,
    /// and survival tracks go out together in one atomic <see cref="Holdings.SaveIfUnsaved"/> write (#12510).
    /// </summary>
    private bool FlushExpeditionSaves()
    {
        bool ok = true;
        ok &= survival.SaveNow();
        ok &= holdings.SaveIfUnsaved();
        ok &= quests.SaveIfUnsaved();
        ok &= trade.SaveIfUnsaved();
        ok &= worldThings.SaveIfUnsaved();
        if (noticing is not null) ok &= noticing.SaveIfUnsaved();
        ok &= player.SaveContinuationNow();
        if (worldLocations is not null) ok &= worldLocations.SaveIfUnsaved();
        ok &= conditions.SaveNow();
        ok &= actors.Save();
        ok &= SaveTownRoutinesIfUnsaved();
        if (combat.Armory.IsDirty) ok &= combat.SaveArmoryNow();
        ok &= combat.SaveFightingNow();
        if (sledWithParty) sled.Save();
        if (boatWithParty) boat.Save();
        ok &= SaveExpeditionRoads();
        return ok;
    }

    private (int Steps, double AppliedSeconds) StepLiveSimulation(double simSeconds)
    {
        if (simulationDriver is null) return (0, 0d);
        autosave?.MarkMeddled("debug.time.step");
        (int steps, double applied) = simulationDriver.StepExplicit(simSeconds);
        SyncTownPeoplePresence();
        PublishAppearanceSnapshot();
        DrawDebugOverlays(steps);
        return (steps, applied);
    }

    private static readonly Part PlayerTimingPart = new("player");
    private static readonly Part ActionsTimingPart = new("actions");
    private static readonly Part SimulationTimingPart = new("simulation");
    private static readonly Part InteractionTimingPart = new("interaction");
    private static readonly Part TerrainTimingPart = new("terrain");
    private static readonly Part SnapshotTimingPart = new("snapshot");

    private System.Numerics.Vector3 CurrentFocusWorldPos() =>
        worldBuilt
            ? (observerCamera.Active ? observerCamera.FocusWorldPos : player.WorldFeetPosition)
            : System.Numerics.Vector3.Zero;

    private System.Numerics.Vector3 CurrentWorldToLocal(System.Numerics.Vector3 world) =>
        worldBuilt && player.InSeparateSpace ? world : frame.ToLocal(world);

    private void DrawDebugOverlays(int steps = 0)
    {
        if (!worldBuilt) return;
        debugOverlays.Draw(CurrentTimingWhere(), CurrentFocusWorldPos(), steps, fromWithin: !observerCamera.Active);
    }

    private string CurrentTimingWhere() =>
        !worldBuilt ? "no world"
        : OnTitle ? "title"
        : mapOpen ? "map"
        : town.Open ? "town"
        : player.ActiveDebugRoom is DebugRoomSession room ? $"room:{room.Spec.Id}"
        : dungeons.ActiveSpace is not null ? "dungeon"
        : townPresence?.Site is TownSite site ? $"town:{site.Key}"
        : "overworld";

    private Inspector? CurrentInspector()
    {
        if (!worldBuilt || !actors.Started) return null;
        return creatures.CreateInspector(
            nameOf: id => creatures.ActorNameForInspector(id),
            formatTime: static seconds => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{seconds:0.0}s"),
            locations: worldLocations?.Authority);
    }

    private IReadOnlyList<DeveloperPage> BuildDeveloperPages() =>
        WanderingDeveloperPages.CreatePages(
            debugOverlays,
            updateTimings,
            ReadDeveloperObserveSnapshot,
            readStrikeLog: () => worldBuilt ? combat.Fighting.Log : null,
            readGoodsSummary: () => worldBuilt ? trade.DeveloperGoodsSummary(townPresence?.Site) : "no world",
            readNoticingSummary: () => worldBuilt && noticing is not null ? noticing.DeveloperNoticingSummary() : "no world",
            readDaysSummary: PeopleDaysReadout,
            readMindsSummary: () => worldBuilt ? creatures.DeveloperMindsSummary() : "no world",
            readViewSnapshot: ReadDeveloperViewSnapshot);

    private DeveloperViewSnapshot ReadDeveloperViewSnapshot()
    {
        if (!worldBuilt)
        {
            return new DeveloperViewSnapshot(
                WorldBuilt: false,
                WorldFovDegrees: options.FieldOfViewDegrees,
                HandFovDegrees: 0d,
                DeveloperHandFovOverride: null,
                CameraMotion: options.CameraMotion,
                AimProgress: 0f,
                Focus: playerInput.Focus,
                MoveStickLatched: playerInput.Stick.MoveStickLatched,
                LookStickLatched: playerInput.Stick.LookStickLatched,
                AssistEnabled: playerInput.Stick.Tuning.AssistEnabled,
                FineAimOverride: playerInput.FineAimOverride,
                Amounts: MotionAmounts.None,
                GaitDistance: 0f,
                LandingCount: 0L,
                CueCount: 0L,
                LastOutcome: "none",
                HitstopRate: 1d,
                ViewOffset: ViewOffset.None,
                RightHand: HandOffset.None,
                LeftHand: HandOffset.None);
        }

        ViewLens lens = player.Camera.Lens(player.InputState.FpsInput);
        BodyMotion m = player.Motion;
        return new DeveloperViewSnapshot(
            WorldBuilt: true,
            WorldFovDegrees: lens.WorldFovDegrees,
            HandFovDegrees: lens.HandFovDegrees,
            DeveloperHandFovOverride: player.Camera.DeveloperHandFovOverride,
            CameraMotion: player.InputState.FpsInput.CameraMotion,
            AimProgress: lens.AimProgress,
            Focus: player.Focus,
            MoveStickLatched: player.InputState.Stick.MoveStickLatched,
            LookStickLatched: player.InputState.Stick.LookStickLatched,
            AssistEnabled: player.InputState.Stick.Tuning.AssistEnabled,
            FineAimOverride: player.InputState.FineAimOverride,
            Amounts: m.Amounts,
            GaitDistance: m.GaitDistance,
            LandingCount: m.LandingCount,
            CueCount: m.CueCount,
            LastOutcome: m.LastCue?.Outcome.ToString() ?? "none",
            HitstopRate: m.HitstopRate,
            ViewOffset: m.ViewOffset,
            RightHand: m.RightHand,
            LeftHand: m.LeftHand);
    }

    private string UseMenuKeysHelp() =>
        playerInput.OnController
            ? "D-pad / LB RB: choose · A / X: act (hold if minded) · B: back"
            : "1–8 or click: act (hold if minded) · Arrows / Enter: choose · Esc / Right-click: back";

    private string TalkKeysHelp() =>
        playerInput.OnController
            ? "D-pad / Stick: choose · A: ask · LT / RT: scroll replies · B: goodbye"
            : "1–9 or click: ask · ↑↓ / Enter: choose · PgUp / PgDn: scroll replies · Esc: goodbye";

    private DeveloperObserveSnapshot ReadDeveloperObserveSnapshot()
    {
        (string playHelpHeading, IReadOnlyList<string> playHelpLines) = WanderingDeveloperPages.BuildPlayHelp(
            playerInput.Controls,
            observerCamera.Mode,
            CurrentTimingWhere(),
            engine.PlayerOptions.ReadLook().SticksSwapped);
        if (!worldBuilt)
        {
            return new DeveloperObserveSnapshot(
                WorldBuilt: false,
                CameraMode: observerCamera.Mode,
                Schematic: observerCamera.Schematic,
                TimeScale: simulationTime.Scale,
                WeatherPreset: SimulationTimeControl.PresetToken(simulationTime.WeatherPreset),
                ClockSummary: "no world",
                ObserverSummary: observerCamera.Readout(),
                ActiveTownSummary: "active=none",
                ActiveDebugRoom: string.Empty,
                AutosaveSummary: "no world",
                Residents: [],
                PlayHelpHeading: playHelpHeading,
                PlayHelpLines: playHelpLines);
        }

        List<DeveloperResidentRow> residents = [];
        string? followedId = observerCamera.Mode == ObserverCameraMode.Follow ? observerCamera.FollowTargetId : null;
        if (townPeople is not null)
        {
            foreach (Modules.People.ActiveTownPersonSnapshot snap in townPeople.AllPeople())
            {
                string hex = snap.Person.Id.ShortHex;
                residents.Add(new DeveloperResidentRow(
                    hex,
                    $"{snap.Person.FullName} · {snap.State} [{snap.Activity}]",
                    followedId is not null && string.Equals(followedId, hex, StringComparison.OrdinalIgnoreCase)));
            }
        }

        string activeTownSummary = townPeople is not null
            ? townPeople.LiveReadout("summary").Split('\n', 2)[0]
            : "active=none";
        return new DeveloperObserveSnapshot(
            WorldBuilt: true,
            CameraMode: observerCamera.Mode,
            Schematic: observerCamera.Schematic,
            TimeScale: simulationTime.Scale,
            WeatherPreset: SimulationTimeControl.PresetToken(simulationTime.WeatherPreset),
            ClockSummary: simulationTime.Readout(conditions.Time),
            ObserverSummary: observerCamera.Readout(),
            ActiveTownSummary: activeTownSummary,
            ActiveDebugRoom: player.ActiveDebugRoom?.Spec.Id ?? string.Empty,
            AutosaveSummary: autosave?.Readout() ?? "none",
            Residents: residents,
            PlayHelpHeading: playHelpHeading,
            PlayHelpLines: playHelpLines,
            Creatures: creatures.DeveloperCreatureRows(followedId),
            FollowedExplain: creatures.FollowedExplainReadout());
    }

    private (System.Numerics.Vector3 CentreWorld, float ReachMetres)? ActiveTownBounds()
    {
        if (!worldBuilt || townPresence?.Site is not TownSite site) return null;
        double groundY = TownGroundAt(site.Frame.X, site.Frame.Z);
        return (new System.Numerics.Vector3((float)site.Frame.X, (float)groundY, (float)site.Frame.Z), (float)site.Settlement.Ground.ReachMetres);
    }

    private void OnSeparateSpaceClosing(SpatialSession session)
    {
        worldThings?.ClearSeparateSpaceThings();
        blast?.ClearSeparateSpaceCharges();
        combat?.Fighting.ClearSeparateSpaceShots(Modules.Actors.GameActors.Land);
        ballistics?.CancelSession(session);
        powderSmoke?.CancelSessionPendingShots(session);
        indoorSmoke.DisposeSessionPlaces(session);
        chemistry.DisposeSessionFire(session);
    }

    private ActiveSmokeSpace ResolveActiveSmokeSpace()
    {
        if (player.ActiveDebugRoom is DebugRoomSession room)
        {
            return new ActiveSmokeSpace(room.Session, IsOverworld: false, IsUnderground: true, TerrainConstants.VoxelSize, Bounds: null);
        }

        if (dungeons.ActiveSpace is DungeonSpace dungeon)
        {
            double voxel = dungeon.Layout.VoxelSize;
            System.Numerics.Vector3 min = DungeonSpace.Origin;
            System.Numerics.Vector3 max = min + new System.Numerics.Vector3(
                (float)(dungeon.Layout.Volume.SizeX * voxel),
                (float)(dungeon.Layout.Volume.SizeY * voxel),
                (float)(dungeon.Layout.Volume.SizeZ * voxel));
            return new ActiveSmokeSpace(dungeon.Session, IsOverworld: false, IsUnderground: true, voxel, (min, max), dungeon.Refresh);
        }

        if (player.InSeparateSpace)
        {
            return new ActiveSmokeSpace(null, IsOverworld: false, IsUnderground: false, TerrainConstants.VoxelSize, Bounds: null);
        }

        return new ActiveSmokeSpace(terrain.ActiveSession, IsOverworld: true, IsUnderground: sky.IsUnderground, TerrainConstants.VoxelSize, Bounds: null);
    }

    private void OnDebugRoomChanged(DebugRoomSession? room)
    {
        guideline?.Reset();
        if (!worldBuilt)
            return;
        combat?.OnDebugRoomEntered(room);
        if (room is null)
        {
            sky.Underground(below: false, conditions.Time);
            return;
        }
        bool hasMist = room.Blueprint.MistRegions.Count > 0;
        sky.Underground(below: hasMist, conditions.Time, skyOpen: false, hallHaze: false, mist: hasMist);
        foreach (DebugRoomCreatureSpawn spawn in room.Blueprint.CreatureSpawns)
            creatures.SpawnInSpace(room.CreatureSpace, spawn.KindId, room.ToSession(spawn.Feet), spawn.Count, spawn.StartState);
    }

    private void RegisterWorldDebugOverlays()
    {
        creatures.BindOverlayToggle((name, on) =>
        {
            debugOverlays.Switch(name, on);
            if (on && worldBuilt) DrawDebugOverlays();
        });
        List<IOverlay> overlays =
        [
            creatures.LabelsOverlay,
            worldThings.CreateOverlay(),
            combat.Fighting.CreateOverlay(),
            combat.Fighting.CreateBlastsOverlay(),
            .. noticing is not null ? new IOverlay[] { noticing.CreateOverlay() } : [],
            new Overlay(
                "debug.rooms",
                "Labels and zone outlines inside artificial debug testing rooms.",
                on =>
                {
                    if (worldBuilt && player.ActiveDebugRoom is DebugRoomSession room)
                        room.CollectOverlay(on);
                }),
            .. CreatePeopleDebugOverlays(),
        ];
        debugOverlays.Are(overlays);
        if (lifecycle == ProductLifecycleState.Running)
            PublishMenu();
    }

    /// <summary>
    /// Changes one option by name through <see cref="WanderingOptions"/> (Engine <c>PlayerOptions</c>)
    /// and applies it immediately to the running world (#12646).
    /// </summary>
    private string ChooseOption(string id, int value)
    {
        string result = options.Change(id, value);
        ApplyOptions();
        return result;
    }

    /// <summary>Applies the current Engine + product options to the world's owners whenever <see cref="WanderingOptions.Revision"/> advances (#12646).</summary>
    private void ApplyOptions()
    {
        if (!worldBuilt) return;
        appliedOptionsRevision = options.Revision;
        PlayerLookReadout look = options.Look;
        int viewDistance = options.ViewDistanceChunks;
        player.FieldOfViewDegrees = options.FieldOfViewDegrees;
        player.ApplyLookOptions(look);
        player.AimAssist.Strength = options.AimHelpStrength;
        player.InputState.SetAssistEnabled(options.AimHelpStrength > 0f);
        actions.HotbarMode = options.HotbarUse;
        combat.SetCameraMotion(options.CameraMotion);
        terrain.ViewDistanceChunks = viewDistance;
        terrain.GroundCoverMetres = options.GroundCoverMetres;
        terrain.SeaWavesEnabled = options.SeaWavesEnabled;
        player.FarDistance = Math.Max(PlayerConstants.CameraFarDistance, FarField.FarthestMetres(viewDistance));
        sky.Options(options.WeatherEffectsPercent / 100f, (float)viewDistance / FarField.DefaultRadiusChunks);
        weather.SetValleyFog(options.ValleyFogStrength);
        if (lifecycle == ProductLifecycleState.Running)
            player.RefreshPublishedState();
    }

    /// <summary>
    /// Collects fresh foe and world-target <see cref="InteractionCandidate"/>s for Engine <see cref="AimAssist"/> (#12728):
    /// awake combat foes, debug-room console buttons, nearby town keepers, and the aimed diggable block when holding a pickaxe.
    /// </summary>
    private List<InteractionCandidate> GatherAimCandidates(System.Numerics.Vector3 eyeWorld, System.Numerics.Vector3 forward)
    {
        const float ButtonAimReach = 4.5f;
        const float ButtonPriority = 1.5f;
        const float DigBlockPriority = 0.75f;
        aimCandidates.Clear();
        if (!worldBuilt) return aimCandidates;

        // 1. Combat foes (creatures / strikable actors)
        combat.CollectFoeAimCandidates(eyeWorld, forward, aimCandidates);

        // 2. World targets: debug room console buttons
        if (player.ActiveDebugRoom is DebugRoomSession room && room.Blueprint.Buttons.Count > 0)
        {
            for (int i = 0; i < room.Blueprint.Buttons.Count; i++)
            {
                DebugRoomButton btn = room.Blueprint.Buttons[i];
                System.Numerics.Vector3 worldPoint = room.ToSession(btn.Position + (System.Numerics.Vector3.UnitY * 0.9f));
                if (System.Numerics.Vector3.Distance(eyeWorld, worldPoint) > ButtonAimReach) continue;
                aimCandidates.Add(new InteractionCandidate(
                    new InteractionTarget(0x4254_4E00_0000_0000UL | (uint)i, 1UL),
                    btn.Id,
                    worldPoint,
                    ButtonAimReach,
                    InteractionVisibility.Visible,
                    InteractionAvailability.Available,
                    Priority: ButtonPriority,
                    Route: InteractionRoute.Unknown));
            }
        }

        // 3. World targets: nearby town keepers/doors (open world only)
        if (!player.InSeparateSpace)
            town.CollectAimCandidates(eyeWorld, aimCandidates);

        // 4. World targets: aimed diggable block when holding a pickaxe
        if (combat.HasPickaxeInHand)
        {
            TerrainPick pick = player.Aim(TerrainConstants.EditReach, forward);
            if (pick.Outcome == TerrainPickOutcome.Picked)
            {
                System.Numerics.Vector3 blockCentre = new(pick.Target.X + 0.5f, pick.Target.Y + 0.5f, pick.Target.Z + 0.5f);
                ulong blockId = (ulong)HashCode.Combine(pick.Target.X, pick.Target.Y, pick.Target.Z);
                aimCandidates.Add(new InteractionCandidate(
                    new InteractionTarget(0x4449_4700_0000_0000UL | (blockId & 0xFFFF_FFFFUL), 1UL),
                    "dig-block",
                    blockCentre,
                    (float)TerrainConstants.EditReach,
                    InteractionVisibility.Visible,
                    InteractionAvailability.Available,
                    Priority: DigBlockPriority,
                    Route: InteractionRoute.Unknown));
            }
        }

        return aimCandidates;
    }

    /// <summary>Start the world's owners and present it; disposes them all if any start fails.</summary>
    private void StartWorld()
    {
        try
        {
            // Vegetation occlusion (#10020) stays the Engine's opt-in default, off: since canopies stopped counting as
            // occluders it hid 1-10% of copies for no world GPU time and cost 0.6-0.85 ms of host render (#10033).
            // `craft.renderer.occlusion on` turns it on for a session.
            terrain.Start();
            decalAtlas.Start();
            player.Start();
            home.Start();
            encounter.Start();
            sled.Start();
            boat.Start();
            foreach (IProductModule module in gameplay)
            {
                module.Start();
            }
            worldThings.BindPlayTime(actions.PlayTime);

            // Restore active combat & blast state AFTER ledger, roster, barriers, combat, and blast sink are started (#13157, #13182).
            combat.RestoreFightingNow(playerKeysReleased: true);
            StartWorldLocations();
            StartExpeditionRoads();

            TakeUpEncounter();
            PublishAppearanceSnapshot();
            PublishMenu();
            ApplyPendingDebugStart();
        }
        catch
        {
            DisposeWorld();
            throw;
        }
    }

    private void StartWorldLocations()
    {
        worldLocations = new Modules.Places.WorldLocations(
            actors.Ledger,
            actors.Roster,
            actors.Player,
            context.Engine,
            store,
            terrain.SaveIdentity,
            Modules.Actors.GameActors.Land);
        actors.Atlas = worldLocations.Atlas;
        actors.WorldLocations = worldLocations;
        worldLocations.Start();
        player.WorldLocations = worldLocations;
        dungeons.WorldLocations = worldLocations;
        worldLocations.CrossingCommitted += OnWorldCrossingCommitted;
        worldLocations.AuthorityChanged += OnLocationsAuthorityChanged;
        actors.Left += OnPlayerOrActorLeft;
        worldThings.BindLocations(worldLocations.Authority, actors.Player);
    }

    private void OnPlayerOrActorLeft(RustyWorlds.Actors.ActorId who, Rusty.Engine.Entities.Actor _)
    {
        if (!worldBuilt || who != actors.Player) return;
        worldThings.ForgetTarget();
        ui.PublishThingsPrompt(null);
    }

    private void ClearThingsWhenAway()
    {
        if (!worldBuilt) return;
        if (worldLocations is not null && !worldLocations.HasLivePlayerBody)
        {
            worldThings.ClearTargetIfAway();
            ui.PublishThingsPrompt(worldThings.CurrentPrompt);
        }
    }

    private void OnLocationsAuthorityChanged(RustyWorlds.Places.Locations authority)
    {
        if (worldBuilt)
            worldThings.BindLocations(authority, actors.Player);
    }

    private void OnWorldCrossingCommitted(RustyWorlds.Places.Trip trip, IReadOnlyList<RustyWorlds.Places.Arrival> arrivals)
    {
        if (!worldBuilt) return;
        worldThings.CarryAcrossOnCrossing(trip, arrivals, player.LocalGaze);
        ui.PublishThingsPrompt(worldThings.CurrentPrompt);
    }

    private void ShiftParticles(System.Numerics.Vector3 offset) => engine.Presentation.ShiftParticles(offset);

    private void ShiftPeoplePresenceOrigin(System.Numerics.Vector3 offset) => peoplePresence?.MoveOrigin(offset);

    private void OnPeoplePresenceOriginCommitted(WorldOriginCommitReceipt receipt) => peoplePresence?.OnOriginCommitted(receipt);

    private void OnWorldThingsRebased(System.Numerics.Vector3 _) => worldThings?.OnOriginRebased();

    private void OnWorldThingsOriginCommitted(WorldOriginCommitReceipt receipt) => worldThings?.OnOriginCommitted(receipt);

    private CarryHand BuildPlayerCarryHand()
    {
        RustyWorlds.Playing.Gaze gaze = player.LocalGaze;
        return new CarryHand(
            actors.Player,
            gaze.Eyes,
            gaze.Forward,
            player.LocalFeetPosition,
            player.YawRadians,
            Alive: !player.Vitals.IsDown,
            Interrupted: combat.Fighting.IsReeling || player.Vitals.IsDown || player.Hazards.SeizedBy is not null);
    }

    private void OnWorldCarryImpact(CarryImpact impact)
    {
        if (!worldBuilt) return;
        System.Numerics.Vector3 localPoint = player.InSeparateSpace ? impact.Point : frame.ToLocal(impact.Point);
        if (impact.HitActor is RustyWorlds.Actors.ActorId hitActor)
        {
            cues.RaiseAt(Cue.Strike, localPoint);
            if (actors.Started && actors.Roster.TryGet(hitActor, out Rusty.Engine.Entities.Actor? actor) && actor is not null)
            {
                actors.Changed();
                if (actor.TryGet(out Modules.People.Townsperson? resident) && resident is not null)
                {
                    resident.Flinch = 1f;
                    townPeople?.FrightenFromNoticing(resident.Person.Id.ShortHex);
                }
            }
        }
        else if (impact.ImpactSpeed >= CarryableCatalog.MinBlowSpeedMps)
        {
            cues.RaiseAt(Cue.Land, localPoint);
        }
    }

    private void OnPlayerInputClearedForThings()
    {
        worldThings?.LetGo();
        if (worldThings?.IsUseMenuOpen != true)
            ui.PublishThingsPrompt(null);
    }

    private string? InvokeDungeonUse()
    {
        long refusedBefore = dungeons.Refused;
        if (dungeons.CanEnter)
        {
            string outcome = dungeons.Enter();
            if (dungeons.Refused == refusedBefore) cues.Raise(Cue.Portal);
            return outcome;
        }
        if (dungeons.CanLeave)
        {
            string outcome = dungeons.Leave();
            if (dungeons.Refused == refusedBefore) cues.Raise(Cue.Portal);
            return outcome;
        }
        return null;
    }

    private string? ToggleBoatViaUse()
    {
        if (player.InSeparateSpace) return null;
        if (boat.TryToggle(player.LocalPosition, out System.Numerics.Vector3? boardAt))
        {
            if (boardAt is System.Numerics.Vector3 at && player.Teleport(at.X, at.Y, at.Z) is null)
            {
                boat.TryToggle(player.LocalPosition, out _);
                return "No room to stand aboard.";
            }
            return null;
        }
        return "Stand closer to the boat.";
    }

    private IEnumerable<(string Key, System.Numerics.Vector3 LocalFeet, RustyWorlds.Walking.BodySize Body)> GatherDoorwayOccupants()
    {
        if (!worldBuilt || player.InSeparateSpace) yield break;
        foreach ((int id, System.Numerics.Vector3 worldFeet, float radius, float height) in creatures.WalkingBodiesWithin(player.WorldFeetPosition, 48d))
            yield return ($"creature:{id}", frame.ToLocal(worldFeet), new RustyWorlds.Walking.BodySize(radius, height));
    }

    private void SyncLiveWorldThings()
    {
        if (!worldBuilt) return;
        if (worldLocations is not null && !worldLocations.HasLivePlayerBody)
        {
            dynamicWorldThings.Clear();
            worldThings.SyncDynamicThings(dynamicWorldThings);
            return;
        }
        worldThings.SyncBuiltStructures(pieces.Set, entities);
        worldThings.SyncNearbyTowers(
            terrain.Recipe.Underground,
            player.WorldFeetPosition,
            isGateShellClosed: placed => towerGates.IsShellClosed(placed, terrain.MaterialAt));
        if (!player.InSeparateSpace)
        {
            worldThings.SyncLiveOccupants(GatherDoorwayOccupants());
            SyncTownWitnessesForThings();
            SyncTownOwnedGoodsForThings();
        }

        dynamicWorldThings.Clear();

        // 1. Debug-room console buttons
        if (player.ActiveDebugRoom is DebugRoomSession room && room.Blueprint.Buttons.Count > 0)
        {
            for (int i = 0; i < room.Blueprint.Buttons.Count; i++)
            {
                DebugRoomButton btn = room.Blueprint.Buttons[i];
                string buttonId = btn.Id;
                string label = !string.IsNullOrEmpty(btn.Prompt) ? btn.Prompt : $"Press {btn.Label}";
                dynamicWorldThings.Add(new DynamicWorldThing(
                    Id: $"roombtn:{buttonId}",
                    Action: "button",
                    Label: label,
                    Detail: btn.Label,
                    LocalPosition: room.ToSession(btn.Position + (System.Numerics.Vector3.UnitY * 1.18f)),
                    ReachMetres: 4.5f,
                    HalfExtents: new System.Numerics.Vector3(0.45f, 0.38f, 0.45f),
                    Run: () => combat.PressButtonFromCommand(buttonId)));
            }
        }

        // 2. Town keepers within range (open world only)
        HashSet<RustyWorlds.Actors.ActorId>? registeredTownActors = null;
        if (!player.InSeparateSpace && !town.Open && townPresence?.Site is TownSite keeperSite)
        {
            System.Numerics.Vector3 eyeLocal = player.LocalEyePosition;
            foreach (PlacedService place in townPresence.Services)
            {
                if ((place.Keeper is not null && !IsServiceKeeperAtCounter(keeperSite, place.Service))
                    || ServiceClosedReason(keeperSite, place.Service) is not null)
                    continue;
                System.Numerics.Vector3 pos = town.KeeperLocalPosition(place);
                if (System.Numerics.Vector3.DistanceSquared(eyeLocal, pos) > 12f * 12f) continue;
                string serviceKey = place.Service;
                string speaker = town.KeeperDisplayName(place);
                string shopGroup = Modules.Trading.WanderingTradeModule.ShopKeyFor(keeperSite.Key, serviceKey);
                Modules.People.PersonRecord? keeperPerson = ResolveAttendingServiceKeeper(keeperSite, serviceKey)
                    ?? ResolveServiceKeeper(keeperSite, serviceKey);
                RustyWorlds.Actors.ActorId? keeperActorId = keeperPerson is not null
                    ? worldThings.KnowOrigin(Modules.People.TownFolk.OriginOf(keeperPerson))
                    : null;
                if (keeperActorId is RustyWorlds.Actors.ActorId seenKeeper)
                    (registeredTownActors ??= []).Add(seenKeeper);
                noticing?.RegisterSideName(shopGroup, place.Name);
                dynamicWorldThings.Add(new DynamicWorldThing(
                    Id: $"keeper:{serviceKey}:{place.Id}",
                    Action: "talk",
                    Label: $"Talk to {speaker}",
                    Detail: place.Name,
                    LocalPosition: pos,
                    ReachMetres: 3.8f,
                    HalfExtents: new System.Numerics.Vector3(0.55f, 0.95f, 0.55f),
                    Run: () =>
                    {
                        if (town.Select(serviceKey))
                        {
                            OpenedTownTalk();
                            return null;
                        }
                        return TalkInTown() ? null : "Move closer to talk.";
                    },
                    OwnerGroup: shopGroup,
                    KeeperActorId: keeperActorId,
                    Collider: place.KeeperSolidId != 0UL ? RustyWorlds.Between.EndpointCollider.StaticMesh(place.KeeperSolidId) : default));
            }

            // 2b. Live outdoors town residents who can receive returned goods belonging to their household or group (#13273 R13273-3).
            if (townPeople?.ActiveSite == keeperSite)
            {
                IReadOnlyList<Modules.People.ActiveTownPersonSnapshot> peopleNow = townPeople.AllPeople();
                for (int i = 0; i < peopleNow.Count; i++)
                {
                    Modules.People.ActiveTownPersonSnapshot snap = peopleNow[i];
                    if (snap.State is not (Modules.People.TownPersonState.Anchored or Modules.People.TownPersonState.Walking))
                        continue;
                    System.Numerics.Vector3 residentLocal = frame.ToLocal(snap.WorldPos) + (System.Numerics.Vector3.UnitY * 0.95f);
                    if (System.Numerics.Vector3.DistanceSquared(eyeLocal, residentLocal) > 12f * 12f)
                        continue;

                    RustyWorlds.Actors.ActorId residentActorId = worldThings.KnowOrigin(Modules.People.TownFolk.OriginOf(snap.Person));
                    if (registeredTownActors is not null && registeredTownActors.Contains(residentActorId))
                        continue;
                    if (!worldThings.TryGetClaimedPackOwnerGroup(residentActorId, out string? claimedOwnerGroup))
                        continue;

                    string ownerGroup = !string.IsNullOrWhiteSpace(claimedOwnerGroup)
                        ? claimedOwnerGroup
                        : !string.IsNullOrEmpty(snap.Person.Home.Service)
                            ? Modules.Trading.WanderingTradeModule.ShopKeyFor(keeperSite.Key, snap.Person.Home.Service)
                            : Modules.Trading.WanderingTradeModule.HouseholdGroupFor(keeperSite.Key, snap.Person.Home.Key);
                    dynamicWorldThings.Add(new DynamicWorldThing(
                        Id: $"resident:{snap.Person.Id.ShortHex}",
                        Action: "give",
                        Label: $"Return goods to {snap.Person.FullName}",
                        Detail: snap.Person.FullName,
                        LocalPosition: residentLocal,
                        ReachMetres: 3.8f,
                        HalfExtents: new System.Numerics.Vector3(0.55f, 0.95f, 0.55f),
                        Run: static () => null,
                        OwnerGroup: ownerGroup,
                        KeeperActorId: residentActorId,
                        OnlyGiveBack: true));
                }
            }
        }

        // 3. Expedition boat (board when moored nearby; unaimed fallback to step ashore while seated)
        if (!player.InSeparateSpace && boat.Boat is Modules.Travel.Boat craft)
        {
            if (boat.Seated)
            {
                dynamicWorldThings.Add(new DynamicWorldThing(
                    Id: "boat:party",
                    Action: "boat",
                    Label: $"Step ashore from the {craft.Spec.Name}",
                    Detail: string.Empty,
                    LocalPosition: player.LocalPosition,
                    ReachMetres: 4.0f,
                    HalfExtents: new System.Numerics.Vector3(1.2f, 0.8f, 1.8f),
                    Run: ToggleBoatViaUse,
                    UnaimedFallback: true,
                    SkipBarrierCheck: true));
            }
            else if (System.Numerics.Vector2.Distance(PlayerGround, craft.Position) <= 12f)
            {
                double groundY = terrain.GroundAt(craft.Position.X, craft.Position.Y);
                double waterY = terrain.Recipe.WaterSurfaceAt((long)Math.Floor(craft.Position.X), (long)Math.Floor(craft.Position.Y));
                double deckY = Math.Max(groundY, waterY) + 0.5d;
                dynamicWorldThings.Add(new DynamicWorldThing(
                    Id: "boat:party",
                    Action: "boat",
                    Label: $"Board the {craft.Spec.Name}",
                    Detail: string.Empty,
                    LocalPosition: frame.ToLocal(craft.Position.X, deckY, craft.Position.Y),
                    ReachMetres: 4.5f,
                    HalfExtents: new System.Numerics.Vector3(1.4f, 0.9f, 2.2f),
                    Run: ToggleBoatViaUse));
            }
        }

        // 4. Expedition sled (opens Sled Cargo directly)
        if (!player.InSeparateSpace && sled.Sled.Within(PlayerGround))
        {
            System.Numerics.Vector2 sp = sled.Sled.Position;
            double sy = terrain.GroundAt(sp.X, sp.Y) + 0.55d;
            dynamicWorldThings.Add(new DynamicWorldThing(
                Id: "sled:party",
                Action: "sled",
                Label: "Open sled cargo",
                Detail: FormattableString.Invariant($"{holdings.SledLoad}/{ItemCatalog.SledLimit} load"),
                LocalPosition: frame.ToLocal(sp.X, sy, sp.Y),
                ReachMetres: 4.5f,
                HalfExtents: new System.Numerics.Vector3(0.85f, 0.65f, 1.35f),
                Run: () =>
                {
                    RequestScreenOpen("sled");
                    return null;
                }));
        }

        // 5. Dungeon entrance / exit (unaimed fallback while standing inside trigger radius)
        if (dungeons.CanEnter && dungeons.ActiveEntranceWorldPosition is System.Numerics.Vector3 entWorld)
        {
            dynamicWorldThings.Add(new DynamicWorldThing(
                Id: "dungeon:enter",
                Action: "enter",
                Label: "Enter dungeon",
                Detail: "A dungeon entrance is here",
                LocalPosition: frame.ToLocal(entWorld),
                ReachMetres: (float)DungeonModule.EnterReachMetres,
                HalfExtents: new System.Numerics.Vector3(1.5f, 1.5f, 1.5f),
                Run: InvokeDungeonUse,
                UnaimedFallback: true));
        }
        else if (dungeons.CanLeave && dungeons.ActiveExitLocalPosition is System.Numerics.Vector3 exitLocal)
        {
            dynamicWorldThings.Add(new DynamicWorldThing(
                Id: "dungeon:leave",
                Action: "leave",
                Label: "Leave dungeon",
                Detail: "The way out is here",
                LocalPosition: exitLocal,
                ReachMetres: (float)DungeonModule.LeaveReachMetres,
                HalfExtents: new System.Numerics.Vector3(1.2f, 1.4f, 1.2f),
                Run: InvokeDungeonUse,
                UnaimedFallback: true));
        }

        worldThings.SyncDynamicThings(dynamicWorldThings);
    }

    private TownSite? townGoodsSyncedSite;
    private ulong townGoodsSyncedRevision;

    /// <summary>
    /// Resolves any deferred restored <see cref="UseBridgeState"/> once player pose, town placement, and live trade
    /// shelf bindings are ready, preventing premature <see cref="UsedHow.BrokeOff"/> on <c>shop-shelf:*</c> reload (#13417).
    /// </summary>
    private void TryCompleteRestoredUseBridgeSync()
    {
        if (!worldBuilt || !worldThings.HasPendingRestoredUseBridge)
            return;
        if (player.InSeparateSpace || (worldLocations is not null && !worldLocations.HasLivePlayerBody))
            return;
        if (!TownPlacementReadyForReload)
            return;
        if (townPresence?.Site is TownSite activeSite
            && (!ReferenceEquals(townGoodsSyncedSite, activeSite) || townGoodsSyncedRevision != townPresence.Revision))
            return;
        worldThings.CompleteRestoredUseBridgeSync();
    }

    private void SyncTownOwnedGoodsForThings()
    {
        if (townPresence?.Site is not TownSite site)
        {
            townGoodsSyncedSite = null;
            townGoodsSyncedRevision = 0;
            return;
        }

        if (ReferenceEquals(townGoodsSyncedSite, site) && townGoodsSyncedRevision == townPresence.Revision)
            return;

        townGoodsSyncedSite = site;
        townGoodsSyncedRevision = townPresence.Revision;

        // 1. Bind every shop/stall counter directly to WanderingTradeModule's live ShelfContainer so
        //    world taking, buying, selling, restocking, and returning share one authoritative stock container
        //    preserved across town revisits and full save/reload (#13273 R13273-2).
        foreach (PlacedService place in townPresence.Services)
        {
            if (!Modules.Trading.TradeCatalog.IsShopService(place.Service)) continue;
            if (!trade.TryBindWorldShopShelf(site, place.Service, out string shopKey, out string shelfThingId, out string placeName, out RustyWorlds.Containers.Container shelfContainer))
                continue;

            noticing?.RegisterSideName(shopKey, placeName);
            (System.Numerics.Vector3 forward, _, float yawRadians) = ServiceBasis(place.Turn);
            double counterX = place.Entrance.X + (forward.X * 0.45d);
            double counterZ = place.Entrance.Z + (forward.Z * 0.45d);
            double counterY = place.Keeper?.Y ?? TownGroundAt(counterX, counterZ);
            worldThings.SyncTownShopCounter(shelfThingId, shopKey, placeName, shelfContainer, counterX, counterY, counterZ, yawRadians);
        }

        // 2. Seed persistent owned loose objects (shop unattended goods, inn crate, occupied household goods)
        //    once per town key so taken or moved stock is never duplicated or respawned on revisit (#13273 R13273-2).
        if (worldThings.HasSeededTown(site.Key))
            return;

        string townTag = ShortTownTag(site.Key);
        foreach (PlacedService place in townPresence.Services)
        {
            (System.Numerics.Vector3 forward, System.Numerics.Vector3 right, float yawRadians) = ServiceBasis(place.Turn);
            if (Modules.Trading.TradeCatalog.IsShopService(place.Service))
            {
                string shopKey = Modules.Trading.WanderingTradeModule.ShopKeyFor(site.Key, place.Service);
                double gx = place.Entrance.X + (forward.X * 1.15d) + (right.X * 0.75d);
                double gz = place.Entrance.Z + (forward.Z * 1.15d) + (right.Z * 0.75d);
                double gy = TownGroundAt(gx, gz);
                CatalogItem displayItem = place.Service switch
                {
                    Modules.Trading.TradeCatalog.ButcherService => ItemCatalog.Meat,
                    Modules.Trading.TradeCatalog.GoodsService => ItemCatalog.Bandage,
                    _ => ItemCatalog.Ration,
                };
                string shortService = place.Service.Length > 4 ? place.Service[..4] : place.Service;
                worldThings.SpawnUnattendedGood(
                    $"tg:{townTag}:{shortService}",
                    gx, gy, gz,
                    shopKey,
                    new Modules.Things.SavedWorldItem(displayItem.Code, 1),
                    yawRadians: yawRadians,
                    ephemeral: false,
                    saveNow: false);
            }
            else if (string.Equals(place.Service, "inn", StringComparison.Ordinal))
            {
                string innGroup = Modules.Trading.WanderingTradeModule.InnGroupFor(site.Key);
                trade.RegisterGroupLabel(innGroup, $"{place.Name}'s");
                noticing?.RegisterSideName(innGroup, place.Name);
                double cx = place.Entrance.X + (forward.X * 1.45d) + (right.X * 1.15d);
                double cz = place.Entrance.Z + (forward.Z * 1.45d) + (right.Z * 1.15d);
                double cy = TownGroundAt(cx, cz);
                worldThings.SpawnLooseObject(
                    $"tic:{townTag}",
                    Modules.Things.WorldContainerKind.SupplyCrate,
                    cx, cy, cz,
                    yawRadians: yawRadians,
                    initialItems:
                    [
                        new Modules.Things.SavedWorldItem(ItemCatalog.Ration.Code, 2),
                        new Modules.Things.SavedWorldItem(ItemCatalog.Oil.Code, 1),
                    ],
                    ownerGroup: innGroup,
                    ephemeral: false,
                    saveNow: false);
            }
        }

        // Seed up to 2 occupied household supplies outside resident doorways owned by their household group.
        Modules.People.TownRoster roster = townPeople?.ActiveSite == site && townPeople.ActiveRoster is Modules.People.TownRoster liveRoster
            ? liveRoster
            : ResolvePeople(site);
        double drawnOffset = TownStanding.Drawn(site.Settlement.Ground, TownGroundAt);
        Modules.People.TownAnchorSet anchors = townPeople?.ActiveSite == site && townPeople.ActiveAnchors is Modules.People.TownAnchorSet liveAnchors
            ? liveAnchors
            : Modules.People.TownAnchors.Build(site, townContent, drawnOffset);

        HashSet<string> seenHomes = new(StringComparer.Ordinal);
        int houseIdx = 0;
        foreach (Modules.People.PersonRecord resident in roster.People.OrderBy(p => p.Home.Key, StringComparer.Ordinal).ThenBy(p => p.Id.Value))
        {
            if (houseIdx >= 2) break;
            if (!string.IsNullOrEmpty(resident.Home.Service)) continue;
            if (!seenHomes.Add(resident.Home.Key)) continue;
            Modules.People.TownAnchor door = anchors.HomeDoorFor(resident.Home);
            if (door.Kind != Modules.People.TownAnchorKind.HomeDoor || !string.IsNullOrEmpty(door.Service)) continue;

            string houseGroup = Modules.Trading.WanderingTradeModule.HouseholdGroupFor(site.Key, resident.Home.Key);
            string familyName = string.IsNullOrWhiteSpace(resident.Surname) ? resident.FullName : resident.Surname;
            trade.RegisterGroupLabel(houseGroup, $"{familyName}'s household");
            noticing?.RegisterSideName(houseGroup, $"{familyName} household");

            System.Numerics.Quaternion doorTurn = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, door.YawRadians);
            (System.Numerics.Vector3 forward, System.Numerics.Vector3 right, float yawRadians) = ServiceBasis(doorTurn);
            double hx = door.WorldPos.X + (forward.X * 1.25d) + (right.X * 0.95d);
            double hz = door.WorldPos.Z + (forward.Z * 1.25d) + (right.Z * 0.95d);
            double hy = TownGroundAt(hx, hz);

            if (houseIdx == 0)
            {
                worldThings.SpawnLooseObject(
                    $"thc:{townTag}:{houseIdx}",
                    Modules.Things.WorldContainerKind.SupplyCrate,
                    hx, hy, hz,
                    yawRadians: yawRadians,
                    initialItems:
                    [
                        new Modules.Things.SavedWorldItem(ItemCatalog.Ration.Code, 1),
                        new Modules.Things.SavedWorldItem(ItemCatalog.Bandage.Code, 1),
                    ],
                    ownerGroup: houseGroup,
                    ephemeral: false,
                    saveNow: false);
            }
            else
            {
                worldThings.SpawnUnattendedGood(
                    $"thg:{townTag}:{houseIdx}",
                    hx, hy, hz,
                    houseGroup,
                    new Modules.Things.SavedWorldItem(ItemCatalog.Ration.Code, 1),
                    yawRadians: yawRadians,
                    ephemeral: false,
                    saveNow: false);

                // Also place a matching porch supply crate for house #1 so stolen loose rations always have
                // a persistent TakesIn return receptacle beside the doorstep even when residents are indoors (#13273 R13273-3).
                double cx = door.WorldPos.X + (forward.X * 1.25d) - (right.X * 0.95d);
                double cz = door.WorldPos.Z + (forward.Z * 1.25d) - (right.Z * 0.95d);
                double cy = TownGroundAt(cx, cz);
                worldThings.SpawnLooseObject(
                    $"thc:{townTag}:{houseIdx}",
                    Modules.Things.WorldContainerKind.SupplyCrate,
                    cx, cy, cz,
                    yawRadians: yawRadians,
                    initialItems:
                    [
                        new Modules.Things.SavedWorldItem(ItemCatalog.Bandage.Code, 1),
                    ],
                    ownerGroup: houseGroup,
                    ephemeral: false,
                    saveNow: false);
            }
            houseIdx++;
        }

        worldThings.MarkTownSeeded(site.Key);
    }

    private static (System.Numerics.Vector3 Forward, System.Numerics.Vector3 Right, float YawRadians) ServiceBasis(System.Numerics.Quaternion turn)
    {
        if (turn == default) turn = System.Numerics.Quaternion.Identity;
        System.Numerics.Vector3 fwd = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, turn);
        fwd.Y = 0f;
        fwd = fwd.LengthSquared() > 1e-6f ? System.Numerics.Vector3.Normalize(fwd) : System.Numerics.Vector3.UnitZ;
        System.Numerics.Vector3 right = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, turn);
        right.Y = 0f;
        right = right.LengthSquared() > 1e-6f ? System.Numerics.Vector3.Normalize(right) : System.Numerics.Vector3.UnitX;
        float yaw = MathF.Atan2(fwd.X, fwd.Z);
        return (fwd, right, yaw);
    }

    private static string ShortTownTag(string townKey)
    {
        uint hash = 2166136261U;
        for (int i = 0; i < townKey.Length; i++)
            hash = (hash ^ townKey[i]) * 16777619U;
        return hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
    }

    private void SyncTownWitnessesForThings()
    {
        if (townPeople is null) return;
        IReadOnlyList<Modules.People.ActiveTownPersonSnapshot> peopleNow = townPeople.AllPeople();
        if (peopleNow.Count == 0)
        {
            worldThings.SyncTownWitnesses([]);
            return;
        }

        Dictionary<Modules.People.PersonId, RustyWorlds.Between.EndpointCollider>? keeperCollidersByPerson = null;
        if (townPresence?.Site is TownSite activeTownSite)
        {
            IReadOnlyList<PlacedService> placedServices = townPresence.Services;
            for (int s = 0; s < placedServices.Count; s++)
            {
                PlacedService svc = placedServices[s];
                if (svc.KeeperSolidId == 0UL || !IsServiceKeeperAtCounter(activeTownSite, svc.Service))
                    continue;
                if (ResolveAttendingServiceKeeper(activeTownSite, svc.Service) is Modules.People.PersonRecord keeper)
                    (keeperCollidersByPerson ??= [])[keeper.Id] = RustyWorlds.Between.EndpointCollider.StaticMesh(svc.KeeperSolidId);
            }
        }

        List<Modules.Handling.TownWitnessSnapshot> witnesses = new(peopleNow.Count);
        for (int i = 0; i < peopleNow.Count; i++)
        {
            Modules.People.ActiveTownPersonSnapshot snap = peopleNow[i];
            Modules.People.PersonRecord person = snap.Person;
            string side = person.Work?.Service is { Length: > 0 } workService
                ? Modules.Trading.WanderingTradeModule.ShopKeyFor(person.SettlementKey, workService)
                : person.SettlementKey;
            List<string> ownedGroups = new(4);
            if (person.Work?.Service is { Length: > 0 } wSvc)
                ownedGroups.Add(Modules.Trading.WanderingTradeModule.ShopKeyFor(person.SettlementKey, wSvc));
            if (person.Home.Service is { Length: > 0 } hSvc)
                ownedGroups.Add(Modules.Trading.WanderingTradeModule.ShopKeyFor(person.SettlementKey, hSvc));
            if (!string.IsNullOrEmpty(person.HouseholdId))
                ownedGroups.Add(person.HouseholdId);
            if (!string.IsNullOrEmpty(person.Home.Key))
                ownedGroups.Add(Modules.Trading.WanderingTradeModule.HouseholdGroupFor(person.SettlementKey, person.Home.Key));
            bool canWitness = snap.State is Modules.People.TownPersonState.Anchored or Modules.People.TownPersonState.Walking;
            RustyWorlds.Between.EndpointCollider keeperCollider = default;
            if (canWitness && keeperCollidersByPerson is not null)
                keeperCollidersByPerson.TryGetValue(person.Id, out keeperCollider);
            witnesses.Add(new Modules.Handling.TownWitnessSnapshot(
                Origin: Modules.People.TownFolk.OriginOf(person),
                HolderId: Modules.Noticing.WanderingNoticingIds.PersonHolderId(person.Id),
                DisplayName: person.FullName,
                Side: side,
                WorldFeet: snap.WorldPos,
                FacingYawRadians: MathF.PI - snap.YawRadians,
                Body: new RustyWorlds.Walking.BodySize(
                    Modules.People.TownPeopleNavigation.HumanCapsuleRadius,
                    (float)person.Look.HeightMetres),
                CanSeeAndHear: canWitness,
                OwnedGroups: ownedGroups,
                Collider: keeperCollider));
        }
        worldThings.SyncTownWitnesses(witnesses);
    }

    private bool ResolveTownGroupMembership(RustyWorlds.Actors.ActorId who, string group)
    {
        if (townPeople is null || string.IsNullOrEmpty(group)) return false;
        IReadOnlyList<Modules.People.ActiveTownPersonSnapshot> peopleNow = townPeople.AllPeople();
        for (int i = 0; i < peopleNow.Count; i++)
        {
            Modules.People.PersonRecord person = peopleNow[i].Person;
            if (worldThings.KnowOrigin(Modules.People.TownFolk.OriginOf(person)) != who) continue;
            if (string.Equals(group, person.SettlementKey, StringComparison.Ordinal)) return true;
            if (person.Work?.Service is { Length: > 0 } workService
                && string.Equals(group, Modules.Trading.WanderingTradeModule.ShopKeyFor(person.SettlementKey, workService), StringComparison.Ordinal))
                return true;
            if (person.Home.Service is { Length: > 0 } homeService
                && string.Equals(group, Modules.Trading.WanderingTradeModule.ShopKeyFor(person.SettlementKey, homeService), StringComparison.Ordinal))
                return true;
            if (string.Equals(group, person.HouseholdId, StringComparison.Ordinal)
                || string.Equals(group, Modules.Trading.WanderingTradeModule.HouseholdGroupFor(person.SettlementKey, person.Home.Key), StringComparison.Ordinal))
                return true;
            return false;
        }
        return false;
    }

    private string? ResolveActorOwnerName(RustyWorlds.Actors.ActorId who)
    {
        if (townPeople is null) return null;
        IReadOnlyList<Modules.People.ActiveTownPersonSnapshot> peopleNow = townPeople.AllPeople();
        for (int i = 0; i < peopleNow.Count; i++)
        {
            Modules.People.PersonRecord person = peopleNow[i].Person;
            if (worldThings.KnowOrigin(Modules.People.TownFolk.OriginOf(person)) == who)
                return person.FullName;
        }
        return null;
    }

    private void DisposeWorld()
    {
        if (!worldBuilt) return;
        worldBuilt = false;
        frame.Rebased -= ShiftParticles;
        frame.Rebased -= ShiftPeoplePresenceOrigin;
        frame.Committed -= OnPeoplePresenceOriginCommitted;
        frame.Rebased -= OnWorldThingsRebased;
        frame.Committed -= OnWorldThingsOriginCommitted;
        player.OnInputCleared -= OnPlayerInputClearedForThings;
        // Keep DiagnosticSavesSuppressed active while tearing down the old world so a diagnostic fast-forward/step
        // session never flushes its accelerated state through module Dispose() or vehicle Save() calls (#11666).
        store.DiagnosticSavesSuppressed = simulationTime.ShouldSuppressSaves;
        if (!OnTitle && !store.DiagnosticSavesSuppressed)
            autosave?.SaveNow(ExpeditionAutosave.Quitting, evenSoSoon: true);
        autosave = null;
        weather.SetDiagnosticOverride(null);
        observerCamera.Reset(() => player.ActivateCamera());
        terrain.SetSchematicClutterHidden(false);
        debugOverlays.Are();
        debugOverlays.AllOff();
        ReleaseTowns();
        creatureStyle.Clear();
        engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
        combat?.AfterAppearanceSnapshot(drawn: false);
        townPresence?.AfterAppearanceSnapshot();
        peoplePresence?.AfterAppearanceSnapshot(drawn: false);
        peoplePortrait?.AfterAppearanceSnapshot(peoplePresence);
        creatureStyle.Dispose();
        placeStudy.Dispose();
        player.DebugRoomClosing -= OnSeparateSpaceClosing;
        dungeons.SpaceClosing -= OnSeparateSpaceClosing;
        packScreen?.Close();
        packScreen?.Dispose();
        wordsLog?.DetachTown();
        townTalk = null;
        ui.BindWorldsPack(null, null);
        ui.BindWorldsCommands(null);
        ui.BindWorldsTalk(null);
        ui.BindWorldsWords(null);
        ResetExpeditionRoads();
        if (worldLocations is not null)
        {
            worldLocations.CrossingCommitted -= OnWorldCrossingCommitted;
            worldLocations.AuthorityChanged -= OnLocationsAuthorityChanged;
            worldLocations = null;
        }
        actors.Left -= OnPlayerOrActorLeft;
        actors.Atlas = null;
        actors.WorldLocations = null;
        player.WorldLocations = null;
        dungeons.WorldLocations = null;
        foreach (IProductModule module in gameplay.Reverse())
        {
            module.Dispose();
        }

        DisposeTowns();
        sled.Save();
        sled.Dispose();
        boat.Save();
        boat.Dispose();
        sky.Dispose();
        decalAtlas.Dispose();
        player.Dispose();
        terrain.Dispose();
        simulationDriver = null;
        simulationTime.Reset();
        store.DiagnosticSavesSuppressed = false;
    }

    public void RegisterDebugCommands(IDebugCommandModuleRegistrar registrar)
    {
        RequireRegistration(registrar.Register(new TravelDebugModule(() => worldBuilt ? TravelReadout() : "no world", kind => worldBuilt ? ForceTravelEvent(kind) : "no world",
            (x, z) => worldBuilt ? BoundReadout(x, z) : "no world", (x, z) => worldBuilt ? PlanReadout(x, z) : "no world",
            place => worldBuilt ? PlanToPlaceReadout(place) : "no world",
            routes: () => worldBuilt ? RoadRoutesReadout() : "no world",
            refusal: () => worldBuilt ? RoadRefusalReadout() : "no world",
            meeting: action => worldBuilt ? RoadMeetingCommand(action) : "no world",
            sightings: () => worldBuilt ? RoadSightingsReadout() : "no world")));
        RequireRegistration(registrar.Register(new WorldMapDebugModule(() => worlds, () => Owner(terrain), () => mapView, style => requestedMapStyle = MapSurfaceStyle.Named(style),
            view => worldBuilt ? MapViewReadout(view) : "no world")));
        RequireRegistration(registrar.Register(new WorldExportDebugModule(() => worlds, EveryTown,
            (site, service) => ResolveServiceKeeper(site, service)?.FullName ?? townContent.Services[service].Role)));
        RequireRegistration(registrar.Register(new Modules.World.MenuDebugModule(
            PauseReadout,
            TitleReadout,
            () => startupMenu.DescribePresetsJson(),
            LaunchDebugStartCommand)));
        RequireRegistration(registrar.Register(new DebugRoomDebugModule(
            listRooms: () => string.Join(" | ", DebugRoomCatalog.All.Select(r => $"{r.Id}: {r.Label}")),
            enterRoom: id =>
            {
                if (!worldBuilt) return "no world";
                if (DebugRoomCatalog.Find(id) is not DebugRoomSpec spec)
                    return $"refused: unknown debug room '{id}' (available: {string.Join(", ", DebugRoomCatalog.All.Select(r => r.Id))})";
                DebugStartPlan plan = startupMenu.ResolveLaunch(spec.Id);
                return RequestDebugStart(plan);
            },
            leaveRoom: () =>
            {
                if (!worldBuilt || player.ActiveDebugRoom is null) return "not in a debug room";
                string left = player.ActiveDebugRoom.Spec.Id;
                player.ReturnFromSeparateSpace();
                PublishAppearanceSnapshot();
                PublishMenu();
                return $"left debug room {left}";
            },
            resetRoom: () =>
            {
                if (!worldBuilt || player.ActiveDebugRoom is null) return "not in a debug room";
                if (!player.ResetDebugRoom()) return "not in a debug room";
                PublishAppearanceSnapshot();
                PublishMenu();
                return player.DebugRoomReadout();
            },
            readout: () => worldBuilt ? player.DebugRoomReadout() : "no world",
            digStrength: value =>
            {
                if (!worldBuilt) return "no world";
                string trimmed = (value ?? "read").Trim();
                if (!string.Equals(trimmed, "read", StringComparison.OrdinalIgnoreCase))
                {
                    if (!DebugRoomDebugModule.TryParseDigStrength(trimmed, out float parsed, out _))
                        return $"refused: expected read, reset, soft, timber, pick, or a non-negative number (not '{value}')";
                    player.DigStrength = parsed;
                }
                return FormattableString.Invariant($"digStrength={player.DigStrength:0.#}");
            })));
        RequireRegistration(registrar.Register(new GuidelineDebugModule(
            status: () => worldBuilt ? guideline.Readout() : "no world",
            toggle: () => worldBuilt ? guideline.ToggleFromCommand() : "no world",
            lay: () => worldBuilt ? guideline.LayFromCommand() : "no world",
            secure: () => worldBuilt ? guideline.SecureFromCommand() : "no world",
            clear: () => { if (!worldBuilt) return "no world"; guideline.Reset(); return guideline.Readout(); },
            tug: () => worldBuilt ? guideline.PulseTugFromCommand() : "no world",
            sever: () => worldBuilt ? guideline.SeverFromCommand() : "no world")));
        RequireRegistration(registrar.Register(new CombatDebugModule(
            status: () => worldBuilt ? combat.Readout() : "no world",
            weapon: id => worldBuilt ? combat.SelectWeaponFromCommand(id) : "no world",
            swing: () => worldBuilt ? combat.SwingFromCommand() : "no world",
            aggro: mode => worldBuilt ? combat.SetAggroFromCommand(mode) : "no world",
            spawn: (kind, count) => worldBuilt ? combat.SpawnInArenaFromCommand(kind, count) : "no world",
            respawn: () => worldBuilt ? combat.RespawnPackFromCommand() : "no world",
            clear: () => worldBuilt ? combat.ClearArenaFromCommand() : "no world",
            button: id => worldBuilt ? combat.PressButtonFromCommand(id) : "no world",
            weaponClip: (clip, sampleSec) => worldBuilt ? combat.PlayWeaponClipFromCommand(clip, sampleSec) : "no world",
            bayonet: mode => worldBuilt ? combat.SetBayonetFromCommand(mode) : "no world",
            stock: mode => worldBuilt ? combat.SetShoulderStockFromCommand(mode) : "no world",
            ready: mode => worldBuilt ? combat.SetReadyFromCommand(mode) : "no world",
            ads: mode => worldBuilt ? combat.SetAdsFromCommand(mode) : "no world",
            reload: () => worldBuilt ? combat.ReloadFromCommand() : "no world",
            armory: () => worldBuilt ? combat.ArmoryFromCommand() : "no world",
            restock: () => worldBuilt ? combat.RestockFromCommand() : "no world",
            gunMelee: () => worldBuilt ? combat.GunMeleeFromCommand() : "no world",
            ballistics: () => worldBuilt ? combat.BallisticsFromCommand() : "no world")));
        RequireRegistration(registrar.Register(new TownDebugModule(() => town.Readout() + ";" + (townPresence?.Readout ?? "placed=none") + (worldBuilt ? $";colliders={terrain.TownColliders}" : ""),
            () => worldBuilt ? TownSites() : "no world", ApproachTown, SelectTownService, ChooseTownService, GotoTown, TownBlocksReadout, TownProbe,
            StandAtTownDoor, TownKeepers, TownSwapsReadout, SwapTownBlock)));
        RequireRegistration(registrar.Register(new Modules.Trading.TradeDebugModule(
            TradePurseReadout, TradeShopReadout, TradePriceReadout, TradeBuyCommand, TradeSellCommand,
            TradeSwapCommand, TradeStealCommand, TradeRestockCommand)));
        RequireRegistration(registrar.Register(new Modules.Noticing.NoticingDebugModule(
            status: () => worldBuilt && noticing is not null ? noticing.ReadoutStatus() : "no active world",
            knows: holder => worldBuilt && noticing is not null ? noticing.TellKnowledge(holder) : "no active world",
            why: (watcher, subject) => worldBuilt && noticing is not null ? noticing.ExplainWhy(watcher, subject) : "no active world",
            follow: id => Modules.Noticing.WanderingNoticingModule.FormatFollowCommand(worldBuilt ? noticing : null, id),
            traces: () => worldBuilt && noticing is not null ? noticing.ReadoutTraces() : "no active world",
            sound: (metres, label) => Modules.Noticing.WanderingNoticingModule.FormatSoundCommand(
                worldBuilt ? noticing : null,
                worldBuilt ? (player.InSeparateSpace ? player.WorldEyePosition : frame.ToLocal(player.WorldEyePosition)) : System.Numerics.Vector3.Zero,
                worldBuilt ? player.WorldFeetPosition : System.Numerics.Vector3.Zero,
                metres,
                label))));
        RequireRegistration(registrar.Register(new Modules.People.PeopleDebugModule(PeopleCensusReadout, InspectPersonReadout, PeopleScheduleReadout, PeopleLiveReadout, PeoplePresenceReadout, PeopleNotablesReadout, HurtPerson, FitResident, PeopleDaysReadout, AnimateResident)));
        RequireRegistration(registrar.Register(new InteractionDebugModule(town.Interactions)));
        RequireRegistration(registrar.Register(entityDebug));
        RequireRegistration(registrar.Register(new OverlaysDebugModule(debugOverlays)));
        RequireRegistration(registrar.Register(new SlowDebugModule(updateTimings)));
        RequireRegistration(registrar.Register(new BlowsDebugModule(() => worldBuilt ? combat.Fighting.Log : null)));
        RequireRegistration(registrar.Register(new ViewDebugModule(
            () => worldBuilt ? player.Camera : null,
            () => worldBuilt ? player.InputState : null,
            () => worldBuilt ? player.Motion : null,
            () => worldBuilt ? player.LocalEyePosition : System.Numerics.Vector3.Zero)));
        RequireRegistration(registrar.Register(new HistoryDebugModule(() => worldBuilt ? holdings.Histories : null, QuestsModule.FormatWorldTime)));
        RequireRegistration(registrar.Register(new QuestsDebugModule(() => worldBuilt ? quests.Quests : null, () => Owner(quests).Clock, QuestsModule.FormatWorldTime, meddling)));
        RequireRegistration(registrar.Register(new InspectDebugModule(CurrentInspector, () => worldBuilt ? creatures.Minds : null)));
        RequireRegistration(registrar.Register(new WorldsMenuDebugModule(BuildDeveloperPages)));
        RequireRegistration(registrar.Register(new ObserverDebugModule(
            observerCamera,
            () => worldBuilt,
            ActiveTownBounds,
            () => (player.WorldPosition, player.YawRadians),
            ResolveObserverFollowTarget,
            () => { if (worldBuilt) { creatures.FollowForExplain(null); player.SetControlFocus(ControlFocus.World, actions.Unified.Presses); player.ActivateCamera(); } },
            hidden => { if (worldBuilt) { terrain.SetSchematicClutterHidden(hidden); PublishAppearanceSnapshot(); } })));
        RequireRegistration(registrar.Register(new TimeDebugModule(
            simulationTime,
            () => worldBuilt,
            () => worldBuilt ? conditions.Time : null,
            StepLiveSimulation,
            channels => { if (worldBuilt) weather.SetDiagnosticOverride(channels); },
            () =>
            {
                store.DiagnosticSavesSuppressed = simulationTime.ShouldSuppressSaves;
                if (simulationTime.ShouldSuppressSaves) autosave?.MarkMeddled("debug.time");
            })));
        RequireRegistration(registrar.Register(productDebug));
        RequireRegistration(registrar.Register(creatureDebug));
        RequireRegistration(registrar.Register(new Modules.Birds.BirdDebugModule(() => Owner(birds), () => Owner(parties))));
        RequireRegistration(registrar.Register(new Modules.Wildlife.WildlifeDebugModule(() => Owner(wildlife),
            () => worldBuilt ? Owner(wildlife).NavigationCost(Owner(creatures).MeasureNavigation) : "no world")));
        RequireRegistration(registrar.Register(new CreatureStyleDebugModule(() => Owner(creatureStyle))));
        RequireRegistration(registrar.Register(new PlaceStudyDebugModule(() => Owner(placeStudy))));
        RequireRegistration(registrar.Register(new DiscoveryDebugModule(() => Owner(discovery))));
        RequireRegistration(registrar.Register(new BlastDebugModule(() => Owner(blast))));
        RequireRegistration(registrar.Register(new BuildDebugModule(() => Owner(build), () => Owner(entityStore), () => Owner(lamps))));
        RequireRegistration(registrar.Register(new SaveDebugModule(engine, store, () => worldBuilt && autosave is not null ? autosave.Readout() : "no world")));
        RequireRegistration(registrar.Register(new WorldConditionsDebugModule(() => Owner(conditions))));
        RequireRegistration(registrar.Register(new WeatherDebugModule(() => Owner(weather), () => Owner(snow), () => Owner(cold), () => Owner(tracks))));
        RequireRegistration(registrar.Register(new Modules.Travel.BoatDebugModule(() => worldBuilt ? BoatReadout() : "no world",
            kind => worldBuilt ? DebugBuildBoat(kind) : "no world",
            (forward, turn, seconds) => worldBuilt ? DebugPaddle(forward, turn, seconds) : "no world",
            () => worldBuilt ? DebugBoard() : "no world",
            (action, speed) => worldBuilt ? DebugTravel(action, speed) : "no world")));
        RequireRegistration(registrar.Register(new Modules.Water.RiverStageDebugModule(() => Owner(riverStage), () => Owner(terrain).Water,
            (x, z) => Owner(terrain).Recipe.GroundAt((long)Math.Floor(x), (long)Math.Floor(z)).Geography.RiverReach)));
        RequireRegistration(registrar.Register(new HorizonDebugModule(() => Owner(horizon), () => Owner(sky))));
        RequireRegistration(registrar.Register(new Modules.Debugging.RendererDebugModule(engine, SnapshotIds, () => worldBuilt ? terrain.Ocean.Readout() : "ocean=none")));
        RequireRegistration(registrar.Register(new SurvivalDebugModule(() => Owner(survival))));
        RequireRegistration(registrar.Register(new InventoryDebugModule(() => Owner(inventory))));
        RequireRegistration(registrar.Register(new ThingsDebugModule(
            readout: () => worldBuilt ? worldThings.Readout() : "no world",
            near: () => worldBuilt ? worldThings.DescribeNear() : "no world",
            useThing: (id, verb) => worldBuilt ? worldThings.UseThing(id, verb) : "no world",
            dropItem: (itemId, count) =>
            {
                if (!worldBuilt) return "no world";
                if (!ItemCatalog.TryFind(itemId, out CatalogItem item))
                    return $"refused: unknown item '{itemId}'";
                if (count <= 0) return "refused: count must be positive";
                SlotContents? held = inventory.Held().FirstOrDefault(s => s.Item == item && s.Count > 0);
                if (held is SlotContents slot)
                    return inventory.Drop(slot.Slot, Math.Min(count, slot.Count), item.Id);
                string bagId = worldThings.DropToGround(player.WorldFeetPosition, player.YawRadians, player.AimForward, item, count);
                return $"dropped {count} {item.Name} into {bagId}";
            },
            carryStatus: () => worldBuilt ? worldThings.Carrying.Readout() : "no world",
            spawnLoose: kindWord =>
            {
                if (!worldBuilt) return "no world";
                if (!CarryableCatalog.TryParseSpawnKind(kindWord, out WorldContainerKind kind))
                    return $"refused: unknown loose object kind '{kindWord}' (use crate, supplies, keg, heavy, parcel, bag)";
                System.Numerics.Vector3 flatForward = new(player.AimForward.X, 0f, player.AimForward.Z);
                flatForward = flatForward.LengthSquared() > 1e-6f
                    ? System.Numerics.Vector3.Normalize(flatForward)
                    : RustyWorlds.Walking.Facing.Forward(player.YawRadians);
                System.Numerics.Vector3 at = player.WorldFeetPosition + (flatForward * 1.6f);
                string id = $"loose:{kindWord.ToLowerInvariant()}:{worldThings.ContainerCount + 1}";
                worldThings.SpawnLooseObject(id, kind, at.X, at.Y, at.Z, player.YawRadians);
                return $"spawned {kind} '{id}' at {at.X:F2},{at.Y:F2},{at.Z:F2}";
            })));
        RequireRegistration(registrar.Register(new DungeonDebugModule(() => Owner(dungeons))));
        RequireRegistration(registrar.Register(new Modules.Debugging.UpdateTimesDebugModule(() => walkingUpdates)));
        RequireRegistration(registrar.Register(new FeedbackDebugModule(() => Owner(feedback))));
        RequireRegistration(registrar.Register(new MusicDebugModule(() => music)));
        RequireRegistration(registrar.Register(new ChemistryDebugModule(() => Owner(chemistry),
            () => { System.Numerics.Vector3 at = Owner(player).WorldPosition; return (at.X, at.Z); }, () => Owner(casting))));
        RequireRegistration(registrar.Register(new SmokeDebugModule(() => Owner(indoorSmoke))));
        RequireRegistration(registrar.Register(new PowderDebugModule(
            () => Owner(powderSmoke),
            () => worldBuilt ? combat.Swing.Equipped.Id : string.Empty,
            () => worldBuilt && combat.HeldView.IsAimingDownSights)));
        RequireRegistration(registrar.Register(CraftPlaytest.Create(() => Owner(player))));
    }

    public void Start()
    {
        RequireState(ProductLifecycleState.Created, nameof(Start));
        try
        {
            ui.OpenStream();
            PublishMenu();
            if (worldBuilt) StartWorld();
            else worldMessage = FirstWorldMessage;
            lifecycle = ProductLifecycleState.Running;
            PublishWorld();
            // Opt into observation updates so a watching page can resume a held world.
            engine.GameplayTime.RunRealtime();
        }
        catch
        {
            music.Dispose();
            ui.Dispose();
            store.Dispose();
            playerInput.Dispose();
            options.Dispose();
            throw;
        }
    }

    public ProductUpdateResult Update(ProductUpdate update)
    {
        RequireState(ProductLifecycleState.Running, nameof(Update));
        using Timings.Update timedUpdate = updateTimings.Begin(update.Facts);
        pauseHandledThisUpdate = false;
        if (HasMusicCatalogReload(update.ContentChanges))
            music.Reload(context.Content);
        if (worldBuilt && options.Revision != appliedOptionsRevision)
            ApplyOptions();
        town.Present(update.Facts.HostElapsedSeconds, InTown());
        music.Present(update.Facts.HostElapsedSeconds, CurrentMusicPlace(), town.Open);
        if (worldBuilt) feedback.SceneGain(town.OutdoorGain);
        bool watching = engine.CameraView.ReadSurface().Watching;
        watched = watching;
        // The clock runs while someone watches and the game is not held under the pause menu or startup title screen (#9916, #11669),
        // or while a pack deed begun in pause is letting its hold-up time pass directly (#12787).
        // While the first world is still preparing (!worldBuilt), keep running so AdmitPreparedWorld() completes promptly.
        bool passingInPause = worldBuilt && paused && !OnTitle && !town.Open && !mapOpen && !simulationTime.Paused && actions.PlayTime.Goes;
        bool heldByMenu = (paused && !passingInPause) || (worldBuilt && OnTitle);
        bool running = watching && !heldByMenu;
        if (!update.Facts.GameplayTimeSelected || (update.Facts.GameplayRate > 0) != running)
            engine.GameplayTime.SetRate(running ? 1 : 0);
        if (!watching)
        {
            if (worldBuilt)
            {
                player.SetControlFocus(ControlFocus.Suspended, actions.Unified.Presses, "unwatched");
                player.ClearInput();
            }
            observerCamera.ClearInput();
            town.ClearInput();
            // The hold takes effect on the next observation. Finish any steps the Engine
            // already admitted so product rules and Engine presentation share that time;
            // then all product work, including streaming and saves, waits for a watcher.
            if (update.Facts.AdmittedStepCount == 0) return ProductUpdateResult.None;
        }
        if (AdmitPreparedWorld() || !worldBuilt)
        {
            HandleWorldActions(update);
            return ProductUpdateResult.None;
        }
        // The player can be hurt whatever this update does: on the map and at rest nothing walks, and the weather still cuts (#12608).
        player.Vitals.Step = ProductStep.From(update.Facts).Step;
        // Options apply in every state, the title screen, pause menu and the map included; play's own actions wait below.
        actions.UpdateOptions(update);
        wordsLog?.HandleInput(update.Input);
        if (HandleTownActions(update)) return ProductUpdateResult.None;
        if (HandleWorldActions(update)) return ProductUpdateResult.None;
        // Keep shared Hotbar.Look visibility flag synced so usability checks only run while hotbar UI is visible (#12729).
        actions.HotbarVisible = !OnTitle && !mapOpen && !awaitingWeatherReveal && !town.Open;
        if (OnTitle)
        {
            if (packScreen.IsOpen) packScreen.Close();
            if (worldThings.IsUseMenuOpen) worldThings.CloseUseList();
            explicitScreenFocusOwner = null;
            player.SetMenuContext(true);
            player.SetControlFocus(ControlFocus.Suspended, actions.Unified.Presses, "title");
            player.ClearInput();
            SyncScreenStickProjection();
            observerCamera.ClearInput();
            mapView?.ClearInput();
            if (update.Facts.AdmittedStepCount == 0) return ProductUpdateResult.None;
            // While waiting on the startup title screen, keep the world frozen without draining survival or advancing time.
            player.HoldResidency();
            PublishAppearanceSnapshot();
            return ProductUpdateResult.None;
        }
        if (paused)
        {
            if (worldThings.IsUseMenuOpen) worldThings.CloseUseList();
            string? pauseScreenOwner = ResolvePausedScreenFocusOwner();
            bool screenOpenInPause = pauseScreenOwner is not null;
            player.SetControlFocus(
                screenOpenInPause ? ControlFocus.Screen : ControlFocus.Suspended,
                actions.Unified.Presses,
                pauseScreenOwner ?? "pause");
            // Keep PlayerControls strictly in MenuOpen so only Pause (Start/Esc) is live and play/radial inputs stay inactive (#12727 R12727-1).
            bool unpauseRequested = player.ConsumeMenuControls(update.Input, (float)Math.Max(0d, update.Facts.HostElapsedSeconds), worldHeld: true);
            if (!screenOpenInPause)
                player.ClearInput();
            SyncScreenStickProjection();
            mapView?.ClearInput();
            if (unpauseRequested)
            {
                // #12787 / #12826 R12826-1: unified stop-or-resume decision (stops passing time and stays paused if active).
                StopOrResumeFromPause();
                return ProductUpdateResult.None;
            }
            if (observerCamera.Active)
            {
                observerCamera.Update(update.Input, update.Facts.HostElapsedSeconds, ResolveObserverFollowTarget);
            }
            DrawDebugOverlays();

            // Unified Player Menu tabs (Pack & Gear, Fieldcraft) remain actionable while paused (#11784 R11784-22);
            // a pack deed (eating/bandaging) lets its hold-up time pass directly via PlayTime (#12787).
            bool hadPassingStep = update.Facts.AdmittedStepCount > 0 && actions.PlayTime.Goes;
            if (!town.Open && !mapOpen)
            {
                bool wasPackOpenInPause = packScreen.IsOpen;
                packScreen.HandleInput(update.Input);
                if (wasPackOpenInPause && !packScreen.IsOpen && string.Equals(explicitScreenFocusOwner, "pack", StringComparison.Ordinal))
                {
                    explicitScreenFocusOwner = "system";
                    SyncControlFocus();
                }
                actions.UpdatePausedMenu(update);
                packScreen.Update();
                if (actions.PlayTime.Goes && !running && watching)
                    engine.GameplayTime.SetRate(1);
                else if (!actions.PlayTime.Goes && running)
                    engine.GameplayTime.SetRate(0);
                SyncMenuPassingProjection();
            }

            if (!hadPassingStep)
            {
                autosave?.Poll();
                return ProductUpdateResult.None;
            }

            // Advance world simulation for the admitted step while a paused pack deed passes time (#12787),
            // keeping player locomotion/camera input cleared behind the menu.
            ProductStep pausedStep = ProductStep.From(update.Facts);
            store.DiagnosticSavesSuppressed = simulationTime.ShouldSuppressSaves;
            player.HoldResidency();
            simulationDriver?.AdvanceFrame(pausedStep);
            if (!simulationTime.Paused)
            {
                foreach (IProductModule module in interactionModules)
                    RunTimedModule(module, pausedStep);
            }
            foreach (IProductModule module in presentationModules)
                RunTimedModule(module, pausedStep);
            terrain.Update(pausedStep);
            SyncTownPeoplePresence();
            PublishAppearanceSnapshot(update.Facts.HostElapsedSeconds);
            if (!actions.PlayTime.Goes)
                engine.GameplayTime.SetRate(0);
            SyncMenuPassingProjection();
            autosave?.Poll();
            return ProductUpdateResult.None;
        }
        if (town.Open)
        {
            if (packScreen.IsOpen) packScreen.Close();
            if (worldThings.IsUseMenuOpen) worldThings.CloseUseList();
            // Talking costs no expedition time (#11405): the clock, survival and creatures wait while the traveller stands
            // where they talked. The town's presentation moves on, and the ground around them stays resident.
            ProductStep talk = ProductStep.From(update.Facts);
            player.SetMenuContext(true);
            player.SetControlFocus(ControlFocus.Screen, actions.Unified.Presses, explicitScreenFocusOwner ?? "town");
            player.ConsumeNonWorldInput(update.Input, (float)Math.Max(0d, update.Facts.HostElapsedSeconds), worldHeld: true);
            SyncScreenStickProjection();
            town.Advance(update.Facts.HostElapsedSeconds);
            SyncTownTalkTarget();
            SyncTownPeoplePresence();
            townPresence?.Advance(update.Facts.HostElapsedSeconds);
            creatureStyle.Advance(update.Facts.HostElapsedSeconds);
            terrain.AdvanceSea(talk.ElapsedSeconds, weather.Hours, sky.Look.Wind, sky.Look.Flow, player.WorldPosition);
            sky.Sway(talk.ElapsedSeconds);
            player.HoldResidency();
            PublishAppearanceSnapshot();
            return ProductUpdateResult.None;
        }
        if (mapOpen)
        {
            if (packScreen.IsOpen) packScreen.Close();
            if (worldThings.IsUseMenuOpen) worldThings.CloseUseList();
            ClearThingsWhenAway();
            player.SetMenuContext(true);
            player.SetControlFocus(ControlFocus.Screen, actions.Unified.Presses, explicitScreenFocusOwner ?? "map");
            player.ConsumeNonWorldInput(update.Input, (float)Math.Max(0d, update.Facts.HostElapsedSeconds), worldHeld: true);
            SyncScreenStickProjection();
            mapView?.Profile.Begin();
            ApplyRequestedMapStyle();
            if (worlds.Preparing)
            {
                mapView?.ClearInput();
                AdvanceMapView();
                mapView?.Profile.End();
                return ProductUpdateResult.None;
            }
            if (pendingEvent is not null)
            {
                mapView?.ClearInput();
            }
            else if (mapView is not null && mapView.SteerWaypoint(update.Input, player.ScreenLookStick))
            {
                try { PlanTravel(mapView.Waypoint, "the waypoint"); }
                catch (FormatException refused) { worldMessage = refused.Message; }
                PublishWorld();
            }
            AdvanceTravel(ProductStep.From(update.Facts).ElapsedSeconds);
            StepExpeditionLanding();
            // A party that stopped where the ground was not made yet settles once it is (#11390).
            player.ArriveIfReady();
            // The walking modules rest while the map is open; the river stage follows the clock regardless (#9878 review).
            riverStage.Follow();
            ShowWeatherOnMap();
            mapView?.Profile.Mark("travel");
            bool mapSteered = pendingEvent is null && mapView is not null && mapView.Steer(update.Input, player.ScreenLookStick);
            if (mapView is not null && (mapSteered | mapView.MarkersStale)) PublishAppearanceSnapshot();
            AdvanceMapView();
            mapView?.Profile.End();
            return ProductUpdateResult.None;
        }
        if (awaitingWeatherReveal)
        {
            weatherRevealWaitSeconds += update.Facts.HostElapsedSeconds;
            bool mapReady = !weather.Bridge.Shown
                || weather.Bridge.ReadStatus().Drawn
                || weatherRevealWaitSeconds >= WeatherRevealTimeoutSeconds;
            if (mapReady)
            {
                awaitingWeatherReveal = false;
                SyncControlFocus();
                PublishWorld();
            }
            else
            {
                player.SetMenuContext(true);
                player.SetControlFocus(ControlFocus.Screen, actions.Unified.Presses, "weather-reveal");
                player.ConsumeNonWorldInput(update.Input, (float)Math.Max(0d, update.Facts.HostElapsedSeconds), worldHeld: true);
                SyncScreenStickProjection();
                observerCamera.ClearInput();
                player.HoldResidency();
                // Destination camera stays active while covered so Engine settle() finishes and applies the new weather map (#12358 R12358-1).
                weather.RefreshForClock();
                PublishAppearanceSnapshot();
                return ProductUpdateResult.None;
            }
        }
        ProductStep step = ProductStep.From(update.Facts);
        walkingUpdates.Begin();
        UpdateBudget.Begin();
        terrain.ClearEngineTime();
        savesAtBegin = EngineClock.Ticks;

        // Complete any pending road landing before player movement, without advancing ExpeditionRoads' clock ahead of GameActors (#13244).
        expeditionRoads?.StepLanding();
        WeatherLook wind = sky.Look;
        terrain.AdvanceSea(step.ElapsedSeconds, weather.Hours, wind.Wind, wind.Flow, player.WorldPosition);
        // The scene wind's lulls and gusts move on too; the weather's update hands them to the Engine.
        sky.Sway(step.ElapsedSeconds);

        // Synchronize diagnostic persistence policy before player continuation or any module can autosave (#11666).
        store.DiagnosticSavesSuppressed = simulationTime.ShouldSuppressSaves;

        // The player moves first on this update's input, then the UI's requests are aimed from
        // where they now look; creatures, discovery and charges then read where the player is and
        // what they asked for this update. While the observer camera is active, the player stays
        // anchored so active-town streaming and simulation continue uninterrupted (#11667).
        using (PlayerTimingPart.Time())
        {
            if (observerCamera.Active)
            {
                player.SetControlFocus(ControlFocus.ExternalView, actions.Unified.Presses, "observer");
                player.ClearInput();
                SyncScreenStickProjection();
                player.HoldResidency();
                observerCamera.Update(update.Input, update.Facts.HostElapsedSeconds, ResolveObserverFollowTarget);
            }
            else if (ResolveUnpausedScreenFocusOwner() is string screenOwner)
            {
                player.SetControlFocus(ControlFocus.Screen, actions.Unified.Presses, screenOwner);
                bool pauseRequested = player.ConsumeMenuControls(
                    update.Input,
                    (float)Math.Max(0d, update.Facts.HostElapsedSeconds),
                    worldHeld: simulationTime.Paused || update.Facts.AdmittedStepCount == 0);
                SyncScreenStickProjection();
                if (pauseRequested)
                {
                    SetPaused(true);
                    return ProductUpdateResult.None;
                }
                player.HoldResidency();
            }
            else if (simulationTime.Paused)
            {
                if (player.Focus == ControlFocus.Screen)
                    SyncControlFocus();
                else
                    player.SetControlFocus(ControlFocus.World, actions.Unified.Presses);
                player.LookWhileWorldPaused(update);
                SyncScreenStickProjection();
            }
            else
            {
                if (worldThings.IsUseMenuOpen)
                    player.SetControlFocus(ControlFocus.Screen, actions.Unified.Presses, "use-menu");
                else if (player.Focus == ControlFocus.Screen)
                    SyncControlFocus();
                else
                    player.SetControlFocus(ControlFocus.World, actions.Unified.Presses);
                player.Update(update);
                if (worldThings.IsUseMenuOpen && worldThings.PushScreenStick(player.ScreenStick))
                {
                    ui.PublishThingsPrompt(worldThings.CurrentPrompt);
                    ui.Publish();
                }
                SyncScreenStickProjection();
            }
        }
        walkingUpdates.Mark("player");
        using (ActionsTimingPart.Time())
        {
            holdings.Provenance.UpdatePlayerPosition(
                player.InSeparateSpace ? "separate" : HoldingsProvenance.OverworldPlace,
                player.WorldFeetPosition,
                player.YawRadians);
            System.Numerics.Vector2 sledAt = sled.Sled.Position;
            holdings.Provenance.UpdateSledPosition(new System.Numerics.Vector3(sledAt.X, (float)terrain.GroundAt(sledAt.X, sledAt.Y), sledAt.Y));

            bool wasUseMenuOpen = worldThings.IsUseMenuOpen;
            if (worldThings.HandleUseInput(update.Input, out string? useOutcome))
            {
                if (!string.IsNullOrEmpty(useOutcome))
                    player.PublishNotice(useOutcome);
                ui.PublishThingsPrompt(worldThings.CurrentPrompt);
                ui.Publish();
            }
            if (wasUseMenuOpen && !worldThings.IsUseMenuOpen)
                SyncControlFocus();
            bool wasPackOpen = packScreen.IsOpen;
            packScreen.HandleInput(update.Input);
            if (wasPackOpen && !packScreen.IsOpen && string.Equals(explicitScreenFocusOwner, "pack", StringComparison.Ordinal))
            {
                explicitScreenFocusOwner = null;
                SyncControlFocus();
            }
            if (packScreen.IsOpen && worldThings.IsUseMenuOpen)
                worldThings.CloseUseList();
            if (!simulationTime.Paused)
            {
                NoteTurnBacks(step.ElapsedSeconds);
                AccrueWalkingFatigue();
                actions.Update(update);
            }
            else if (!town.Open && !mapOpen)
            {
                actions.UpdatePausedMenu(update);
            }
            packScreen.Update();
            FollowTowns(update.Facts.HostElapsedSeconds);
        }
        walkingUpdates.Mark("actions");

        // Route active world simulation modules and TownPeopleSim through the unified bounded SimulationTickDriver (#11666).
        using (SimulationTimingPart.Time())
            simulationDriver?.AdvanceFrame(step);
        if (expeditionRoads is { IsActive: false })
            expeditionRoads.SyncClockTo(conditions.Time.Seconds);
        using (InteractionTimingPart.Time())
        {
            if (!simulationTime.Paused)
            {
                foreach (IProductModule module in interactionModules)
                    RunTimedModule(module, step);
            }

            foreach (IProductModule module in presentationModules)
                RunTimedModule(module, step);
        }

        if (player.ActiveDebugRoom is DebugRoomSession activeRoom && !simulationTime.Paused)
        {
            activeRoom.UpdateMistStirrers(
                step.ElapsedSeconds,
                player.WorldFeetPosition,
                creatures.BodyPointsWithin(player.WorldFeetPosition, Modules.Dungeons.MistEddies.StirWithinMetres));
        }

        FollowFight();
        if (!simulationTime.Paused)
            autosave?.Passed(step.ElapsedSeconds);
        autosave?.Poll();
        walkingUpdates.Mark("modules");
        using (TerrainTimingPart.Time())
        {
            terrain.Update(step);
            SyncTownPeoplePresence();
        }
        walkingUpdates.Mark("terrain");
        using (SnapshotTimingPart.Time())
        {
            creatureStyle.Advance(update.Facts.HostElapsedSeconds);
            SyncLiveWorldThings();
            if (!observerCamera.Active)
            {
                RustyWorlds.Playing.Gaze gaze = player.LocalGaze;
                worldThings.RefreshGaze(gaze.Eyes, gaze.Forward);
                ui.PublishThingsPrompt(worldThings.CurrentPrompt);
            }
            else
            {
                if (worldThings.IsUseMenuOpen) worldThings.CloseUseList();
                ui.PublishThingsPrompt(null);
            }
            TryCompleteRestoredUseBridgeSync();
            PublishSled();
            SyncLivePlace();
            PublishAppearanceSnapshot(update.Facts.HostElapsedSeconds);
        }
        activeTypedGame?.OnProductStepped(step.ElapsedSeconds);
        DrawDebugOverlays((int)update.Facts.AdmittedStepCount);
        walkingUpdates.Mark("snapshot");
        walkingUpdates.End(step.Step);
        UpdateBudget.End();
        return ProductUpdateResult.None;
    }

    /// <summary>How long the walking updates take (#10889), for the readout.</summary>
    private readonly UpdateTimes walkingUpdates = new();

    /// <summary>Whether someone watched at the last update: the walking update rests while nobody does.</summary>
    private bool watched = true;

    /// <summary>
    /// Why the walking update rests now, with the assisted command that lets it run, or null while it runs (#11291): a new world
    /// opens on the map, and a hold set while it rests would otherwise wait in silence.
    /// </summary>
    private string? WalkingRests() =>
        mapOpen ? "the map is open (craft.world.view close)"
        : town.Open ? "a keeper is talking (craft.town.select back)"
        : OnTitle ? "the title screen is open (craft.menu.title off)"
        : paused ? "the game is paused (craft.menu.pause off)"
        : !watched ? "nobody is watching"
        : null;

    /// <summary>The product's time in the Engine services <see cref="EngineClock"/> counts, as this walking update began (#10907).</summary>
    private long savesAtBegin;

    /// <summary>A module whose update takes this long is named in a slow update's breakdown.</summary>
    private const double SlowModuleMs = 2d;

    public void Pause()
    {
        RequireState(ProductLifecycleState.Running, nameof(Pause));
        lifecycle = ProductLifecycleState.Paused;
    }

    public void Resume()
    {
        RequireState(ProductLifecycleState.Paused, nameof(Resume));
        lifecycle = ProductLifecycleState.Running;
    }

    public void Restart()
    {
        if (lifecycle is not (ProductLifecycleState.Running or ProductLifecycleState.Paused))
        {
            throw new InvalidOperationException($"{nameof(Restart)} requires a running or paused product.");
        }

        if (!worldBuilt)
        {
            lifecycle = ProductLifecycleState.Running;
            engine.GameplayTime.RunRealtime();
            return;
        }

        town.Back();
        packScreen.Close();
        ResetSledNotice();
        ui.ResetOutcomes();
        holdings.Provenance.ClearHistories();
        terrain.Restart();
        player.Restart();
        actions.Restart();
        foreach (IProductModule module in gameplay)
        {
            module.Restart();
        }

        worldLocations?.Restart();
        RestartTownRoutines();
        encounter.Set(Modules.Travel.TravelEncounter.None);
        ResetExpeditionRoads(clearSave: true);
        StartExpeditionRoads();
        autosave?.Reset();
        PublishAppearanceSnapshot();
        lifecycle = ProductLifecycleState.Running;
        engine.GameplayTime.RunRealtime();
    }

    public void Shutdown()
    {
        if (lifecycle == ProductLifecycleState.Disposed)
        {
            throw new ObjectDisposedException(nameof(CraftSurviveProduct));
        }

        if (worldBuilt) { town.Back(); sky.Dispose(); }
        lifecycle = ProductLifecycleState.Shutdown;
    }

    public void Dispose()
    {
        if (lifecycle == ProductLifecycleState.Disposed)
        {
            return;
        }

        if (lifecycle != ProductLifecycleState.Shutdown)
        {
            Shutdown();
        }

        // The snapshot lets go of the map's appearances before they are disposed.
        activeTypedGame?.Dispose();
        activeTypedGame = null;
        town.Back();
        observerCamera.Dispose();
        debugOverlays.Are();
        debugOverlays.AllOff();
        townPresence?.Release();
        if (worldBuilt)
        {
            creatureStyle.Clear();
        }

        engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
        town.Dispose();
        music.Dispose();
        mapView?.Dispose();
        if (worldBuilt)
        {
            frame.Rebased -= ShiftParticles;
        frame.Rebased -= ShiftPeoplePresenceOrigin;
            frame.Committed -= OnPeoplePresenceOriginCommitted;
            frame.Rebased -= OnWorldThingsRebased;
            frame.Committed -= OnWorldThingsOriginCommitted;
            player.OnInputCleared -= OnPlayerInputClearedForThings;
            player.DebugRoomClosing -= OnSeparateSpaceClosing;
            dungeons.SpaceClosing -= OnSeparateSpaceClosing;
            if (worldLocations is not null)
            {
                worldLocations.CrossingCommitted -= OnWorldCrossingCommitted;
                worldLocations.AuthorityChanged -= OnLocationsAuthorityChanged;
            }
            store.DiagnosticSavesSuppressed = simulationTime.ShouldSuppressSaves;
            if (!store.DiagnosticSavesSuppressed && (!OnTitle || (autosave?.IsDue ?? false) || holdings.Unsaved))
                autosave?.SaveNow(ExpeditionAutosave.Quitting, evenSoSoon: true);
            autosave = null;
            creatureStyle.Dispose();
            placeStudy.Dispose();
            foreach (IProductModule module in gameplay.Reverse())
            {
                module.Dispose();
            }

            DisposeTowns();

            packScreen?.Close();
            packScreen?.Dispose();
            wordsLog?.Dispose();
            wordsLog = null;
            townTalk = null;
            actions.Dispose();
            player.Dispose();
            terrain.Dispose();
            worldBuilt = false;
        }

        ui.Dispose();
        store.Dispose();
        playerInput.Dispose();
        options.Dispose();
        lifecycle = ProductLifecycleState.Disposed;
    }

    private void RequireState(ProductLifecycleState expected, string operation)
    {
        if (lifecycle != expected)
        {
            throw new InvalidOperationException(
                $"{operation} requires {expected} but CraftSurvive is {lifecycle}.");
        }
    }

    /// <summary>A world owner for diagnostics, or a named pending answer before the first world exists.</summary>
    private T Owner<T>(T? owner) where T : class => WorldOwners.Require(worldBuilt, owner);

    private static void RequireRegistration(DebugCommandRegistrationResult registration)
    {
        if (!registration.Succeeded)
        {
            throw new InvalidOperationException(registration.Message);
        }
    }

    /// <summary>The overworld's water, studies, places, build pieces and wildlife, unless the player is in a separate space (a dungeon or a study).</summary>
    /// <summary>The open world's facts, added to the snapshot's list (#10907); none in a separate space.</summary>
    private void AddOverworldFacts(List<AppearanceFact> into)
    {
        if (player.InSeparateSpace) return;
        Gather("water", () => terrain.WaterFacts);
        Gather("study", () => terrain.StudyFacts);
        if (!observerCamera.Schematic) Gather("places", () => terrain.PlaceFacts);
        Gather("pieces", pieces.Facts);
        Gather("chemistry", () => chemistry.OverlayFacts);
        if (!observerCamera.Schematic)
        {
            Gather("birds", () => birds.AppearanceFacts);
            Gather("parties", () => parties.AppearanceFacts);
        }
    }

    /// <summary>Adds an owner's facts to the snapshot's list, noting a slow one's time and count (#10907).</summary>
    private void Gather(string owner, Func<IEnumerable<AppearanceFact>> facts)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp(), allocated = GC.GetAllocatedBytesForCurrentThread();
        int before = snapshotFacts.Count;
        snapshotOwners.Add((owner, before));
        snapshotFacts.AddRange(facts());
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (ms >= SlowSnapshotPartMs || bytes >= LargeSnapshotPartBytes)
        {
            snapshotParts.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{owner}={ms:F1}x{snapshotFacts.Count - before}/{bytes / 1024}KB"));
        }
    }

    /// <summary>Which owner gave each run of the last snapshot's facts: its name and where its facts begin.</summary>
    private readonly List<(string Owner, int From)> snapshotOwners = [];

    /// <summary>How many duplicated ids the snapshot readout lists at most.</summary>
    private const int MostDuplicatesListed = 12;

    /// <summary>
    /// The last published snapshot's object ids (#11361): how many facts, how many distinct ids, and every id two facts
    /// share, with the owners that gave them. Two facts with one id draw as one object, so one of them is lost.
    /// </summary>
    internal string SnapshotIds()
    {
        if (!worldBuilt)
        {
            return "no world";
        }

        if (snapshotOwners.Count == 0)
        {
            return "the map's snapshot is published, not the walking session's";
        }

        string OwnerOf(int index) => snapshotOwners.Last(o => o.From <= index).Owner;
        Dictionary<ulong, List<int>> byId = [];
        for (int i = 0; i < snapshotFacts.Count; i++)
        {
            ulong id = snapshotFacts[i].ObjectId;
            if (!byId.TryGetValue(id, out List<int>? at))
            {
                byId[id] = at = [];
            }

            at.Add(i);
        }

        KeyValuePair<ulong, List<int>>[] shared = [.. byId.Where(e => e.Value.Count > 1).OrderBy(e => e.Key)];
        string owners = string.Join(" ", snapshotOwners.Select((o, k) => $"{o.Owner}={(k + 1 < snapshotOwners.Count ? snapshotOwners[k + 1].From : snapshotFacts.Count) - o.From}"));
        string listed = string.Join(" ", shared.Take(MostDuplicatesListed).Select(e => $"0x{e.Key:X}x{e.Value.Count}({string.Join(",", e.Value.Select(OwnerOf).Distinct())})"));
        return $"facts={snapshotFacts.Count} ids={byId.Count} shared={shared.Length} [{owners}]{(shared.Length > 0 ? " duplicated: " + listed : "")}";
    }

    private const double SlowSnapshotPartMs = 1d;
    private const long LargeSnapshotPartBytes = 32 * 1024;
    private readonly List<string> snapshotParts = [];

    /// <summary>The style tests' creatures and the place study's variants, unless the player is in a separate space.</summary>
    private IEnumerable<AppearanceFact> StyleFacts() => player.InSeparateSpace ? [] : [.. creatureStyle.Facts, .. placeStudy.Facts];

    /// <summary>The product's one complete appearance snapshot: every object it publishes.</summary>
    private void PublishAppearanceSnapshot(double deltaSeconds = 0d)
    {
        if (!worldBuilt)
        {
            engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
            return;
        }

        // The facts are gathered into one list kept across updates (#10907): a new array of a few thousand every update went to
        // the large object heap and brought on the collector's slow collections.
        ReadOnlySpan<AppearanceFact> facts;
        bool sceneDrawn = town.Open || !mapOpen || mapView is null;
        bool showFirstPerson = sceneDrawn && !observerCamera.Active && !town.Open && !OnTitle;
        if (sceneDrawn)
        {
            snapshotFacts.Clear();
            snapshotParts.Clear();
            snapshotOwners.Clear();
            // Wildlife draws its herds in the walking session and hostile animals in whatever space they live in (#10876).
            Gather("wildlife", () => wildlife.AppearanceFacts);
            Gather("dungeons", () => dungeons.AppearanceFacts);
            if (player.ActiveDebugRoom is DebugRoomSession activeDebugRoom)
                Gather("debugRoom", () => activeDebugRoom.AppearanceFacts);
            Gather("guideline", () => guideline.AppearanceFacts);
            Gather("combat", () => combat.AppearanceFacts(showFirstPerson));
            Gather("sled", SledFacts);
            Gather("boat", BoatFacts);
            Gather("things", () => worldThings.AppearanceFacts());
            AddOverworldFacts(snapshotFacts);
            if (!observerCamera.Schematic) Gather("horizon", () => horizon.Facts);
            Gather("town", TownFacts);
            peoplePresence?.BeforeAppearanceSnapshot(drawn: watched && sceneDrawn);
            Gather("people", PeopleFacts);
            if (!observerCamera.Schematic) Gather("style", StyleFacts);
            facts = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(snapshotFacts);
        }
        else
        {
            snapshotOwners.Clear();
            facts = mapView!.Facts;
        }

        mapView?.Profile.Mark("snapshot.facts");
        // The Engine's publish, and the retired resources the owners let go after it, are the Engine's share (#10907).
        long publishing = System.Diagnostics.Stopwatch.GetTimestamp();
        // Worn pieces are hung from their joints first: the snapshot keeps a binding, but cannot make one (#10956).
        wildlife.BeforeAppearanceSnapshot(drawn: sceneDrawn);
        engine.Graphics.PublishSnapshot(facts);
        mapView?.Profile.Mark("snapshot.publish");
        wildlife.AfterAppearanceSnapshot(drawn: sceneDrawn);
        birds.AfterAppearanceSnapshot();
        parties.AfterAppearanceSnapshot();
        dungeons.AfterAppearanceSnapshot();
        guideline.AfterAppearanceSnapshot();
        combat.AfterAppearanceSnapshot(drawn: showFirstPerson);
        terrain.AfterAppearanceSnapshot();
        chemistry.AfterAppearanceSnapshot();
        townPresence?.AfterAppearanceSnapshot();
        peoplePresence?.AfterAppearanceSnapshot(
            drawn: watched && (town.Open || !mapOpen || mapView is null),
            deltaSeconds: deltaSeconds > 0d ? deltaSeconds : 1d / 60d);
        peoplePortrait?.AfterAppearanceSnapshot(peoplePresence, deltaSeconds > 0d ? deltaSeconds : 1d / 60d);
        creatureStyle.AfterAppearanceSnapshot();
        if (mapOpen) mapView?.AfterAppearanceSnapshot();
        EngineClock.Add(System.Diagnostics.Stopwatch.GetTimestamp() - publishing);
        mapView?.Profile.Mark("snapshot.after");
    }

    private readonly List<AppearanceFact> snapshotFacts = [];

    private static bool HasMusicCatalogReload(ReadOnlySpan<ContentChange> changes)
    {
        foreach (ContentChange change in changes)
        {
            if (string.Equals(change.Path, MusicCatalog.ContentPath, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private MusicPlace CurrentMusicPlace()
    {
        if (!worldBuilt || OnTitle)
            return new MusicPlace(OnTitle: true);

        System.Numerics.Vector3 feet = player.WorldFeetPosition;
        bool isNight = WorldClock.IsNight(conditions.Time.DayFraction);
        string? buildingService = town.Open ? town.Selected?.Service : null;
        string? undergroundKind = dungeons.ActiveUndergroundMusicKind(feet);
        if (undergroundKind is not null)
        {
            return new MusicPlace(
                BuildingService: buildingService,
                UndergroundKind: undergroundKind,
                IsNight: isNight,
                SiteSeed: dungeons.ActiveUndergroundSeed);
        }

        string? settlementKind = null;
        string? namedPlace = null;
        long siteSeed = 0;
        if (InTown() && town.Site is TownSite site)
        {
            settlementKind = site.Settlement.Kind == SettlementKind.TradingPost
                ? "trading-post"
                : site.Settlement.Kind.ToString().ToLowerInvariant();
            if (site.Settlement.Capital)
                namedPlace = "port-lee";
            siteSeed = StableSeed(site.Key);
        }

        (bool inCanyon, bool isRuinCanyon) = terrain.Recipe.CanyonKindAt(feet.X, feet.Z);
        string? poiKind = null;
        if (isRuinCanyon)
        {
            poiKind = "ruin-canyon";
        }
        else if (settlementKind is null)
        {
            musicPois.Clear();
            double poiRadius = music.Thresholds.PoiRadiusMetres;
            terrain.Recipe.Placement.CollectSitesNear((long)Math.Floor(feet.X), (long)Math.Floor(feet.Z), poiRadius, musicPois);
            double bestSq = poiRadius * poiRadius;
            foreach (PoiSite candidate in musicPois)
            {
                string? mapped = candidate.Kind switch
                {
                    PoiKind.StandingStones => "standing-stones",
                    PoiKind.Ruin => "ruin",
                    PoiKind.Spring => "spring",
                    _ => null,
                };
                if (mapped is null) continue;
                double dx = candidate.X - feet.X, dz = candidate.Z - feet.Z;
                double sq = (dx * dx) + (dz * dz);
                if (sq < bestSq)
                {
                    bestSq = sq;
                    poiKind = mapped;
                    siteSeed = StableSeed(candidate.Id);
                }
            }
        }

        EnvironmentSample sample = weather.Here;
        WeatherLook look = sky.Look;
        string? specialWeather = null;
        if (look.Fall == WeatherFall.Glitter || sample.Channels.Arcane >= music.Thresholds.SpecialWeatherStrength)
            specialWeather = "glass";
        else if (look.Fall == WeatherFall.Dust)
            specialWeather = "sand";

        MapBiome biome = MapBiomes.Classify(worlds.Current.Map.Sample(feet.X, feet.Z));
        return new MusicPlace(
            NamedPlaceId: namedPlace,
            BuildingService: buildingService,
            PoiKindId: poiKind,
            SettlementKindId: settlementKind,
            SpecialWeatherId: specialWeather,
            Biome: biome,
            InCanyon: inCanyon,
            IsNight: isNight,
            Raining: look.Fall == WeatherFall.Rain,
            Snowing: look.Fall == WeatherFall.Snow,
            Precipitation: weather.LocalChannels.Precipitation,
            SiteSeed: siteSeed);
    }

    private static long StableSeed(string value)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char ch in value)
            hash = (hash ^ ch) * 1099511628211UL;
        return unchecked((long)hash);
    }

    private enum ProductLifecycleState
    {
        Created,
        Running,
        Paused,
        Shutdown,
        Disposed,
    }
}
