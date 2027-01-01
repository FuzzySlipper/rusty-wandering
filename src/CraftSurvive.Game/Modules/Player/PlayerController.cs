using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Interaction;
using RustyWorlds.Actors;
using RustyWorlds.Footwork;
using RustyWorlds.Holding;
using RustyWorlds.Moving;
using RustyWorlds.Places;
using RustyWorlds.Playing;
using RustyWorlds.Pressing;
using RustyWorlds.Walking;
using BoundSide = CraftSurvive.Game.Modules.WorldGen.BoundSide;
using TerrainVoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;
using WorldsBarriers = RustyWorlds.Between.Barriers;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// Product-owned player policy: it reads input, steps the Engine's character controller, aims
/// edits, and keeps the player's pose in world coordinates. It owns the player's vitals and
/// progress and applies the respawn they request. The camera, the water and climb decisions, input
/// diagnostics and world-origin rebasing are its parts; Engine services integrate look,
/// collision, world origin and the camera view.
/// </summary>
internal sealed partial class PlayerController : IDisposable
{
    internal static readonly ComponentType<PlayerRuntimeComponent> RuntimeComponent =
        ComponentType<PlayerRuntimeComponent>.Create(
            ProductComponentKeys.Create(ProductIds.PlayerRuntimeComponent));

    private readonly IEngineContext engine;
    private readonly TerrainWorld terrain;
    private readonly WorldFrame frame;
    private readonly ProductUiPublisher ui;
    private readonly Cues cues;
    private readonly PlayerFootstepFeedback footstepFeedback;
    private readonly PlayerInputState input;
    private readonly bool ownsInput;
    private readonly PlayerInputDiagnostics diagnostics = new();
    private readonly PlayerWaterProbe water;
    private readonly PlayerClimbProbe climb;
    private readonly PlayerCamera camera;
    private readonly BodyMotion bodyMotion = new(amounts: MotionAmounts.Gentle);
    private readonly Func<Vector2, float, bool, Vector2> stickHelpDelegate;

    private const int ClosedVolumeCapacity = 128;
    private const float ClosedVolumeTrackRadiusMetres = 8f;
    private readonly record struct ClosedWorldBox(Vector3 MinWorld, Vector3 MaxWorld);
    private readonly ClosedWorldBox[] closedWorldBoxes = new ClosedWorldBox[ClosedVolumeCapacity];
    private readonly ClosedVolume[] closedSceneBuffer = new ClosedVolume[ClosedVolumeCapacity];
    private int closedBoxCount;
    private int closedBoxWriteCursor;
    private long lastObservedPiecesRevision = -1L;
    private bool blowHurtTriggeredThisUpdate;

    /// <summary>The first-person camera, once created.</summary>
    internal Camera? ViewCamera => camera.Handle;

    /// <summary>First-person camera adapter over shared <see cref="FirstPersonView"/> (#13264).</summary>
    internal PlayerCamera Camera => camera;

    /// <summary>Shared first-person view policy owning authoritative <see cref="LookState"/>, lenses, visual motion bounds, and explicit cuts (#13264).</summary>
    internal FirstPersonView View => camera.View;

    /// <summary>Shared first-person gait, landing dip, and per-hand blow motion policy (#13264).</summary>
    internal BodyMotion Motion => bodyMotion;

    /// <summary>Current stick/pointer focus owner (<see cref="StickControl.Focus"/>, #13264).</summary>
    internal ControlFocus Focus => input.Focus;

    /// <summary>Post-deadzone, latch-protected screen navigation stick (<see cref="StickFrame.ScreenStick"/>, #13264).</summary>
    internal Vector2 ScreenStick => input.ScreenStick;

    /// <summary>Whether the look/right stick is suppressed on Screen/Map entry until returning to rest (#13264 R13264-3).</summary>
    internal bool ScreenLookStickLatched => input.ScreenLookStickLatched;

    /// <summary>Post-deadzone, entry-latch-protected right/look stick for Map waypoint &amp; orbit controls (#13264 R13264-3).</summary>
    internal Vector2 ScreenLookStick => input.ScreenLookStick;

    /// <summary>Authoritative gaze ray in scene-local coordinates, unaffected by purely visual eye motion (#13264).</summary>
    internal Gaze LocalGaze => camera.GazeAt(EyePosition());

    /// <summary>Authoritative gaze ray in world coordinates, unaffected by purely visual eye motion (#13264).</summary>
    internal Gaze WorldGaze => camera.GazeAt(WorldEyePosition);

    /// <summary>Optional reader supplying <see cref="ActionCalm"/> for <see cref="BodyMotion"/> (wired by <c>CombatModule</c>, #13264).</summary>
    internal Func<ActionCalm>? ReadActionCalm { get; set; }

    /// <summary>Triggers one resolved gameplay blow cue on shared <see cref="BodyMotion"/> without altering authoritative <see cref="Gaze"/> (#13264).</summary>
    internal void TriggerBlowMotion(in BlowCue cue)
    {
        bodyMotion.Trigger(in cue);
        if (cue.Outcome == BlowOutcome.Hurt)
            blowHurtTriggeredThisUpdate = true;
    }

    /// <summary>Optional <see cref="IRosterRules"/> supplying connected-place rules for <see cref="RecoveryRules.Places"/> (#13264).</summary>
    internal IRosterRules? RecoveryPlaces { get; set; }

    /// <summary>The first-person field of view in degrees: the player's option (#9759).</summary>
    internal double FieldOfViewDegrees
    {
        get => camera.FieldOfViewDegrees;
        set => camera.FieldOfViewDegrees = value;
    }

    /// <summary>Narrows the view as a gun is aimed (0 to 1); the gun itself eases to its own field of view.</summary>
    internal void AimView(float aiming, float viewmodelFovDegrees)
    {
        camera.Aiming = aiming;
        camera.AimedViewmodelFovDegrees = viewmodelFovDegrees;
    }

    /// <summary>A gun is up and its sights stand in for the crosshair.</summary>
    internal bool AimingThroughSights => camera.Aiming > 0.35f;

    /// <summary>The first-person camera's far clip in metres: as far as the far field draws.</summary>
    internal double FarDistance
    {
        get => camera.FarDistance;
        set => camera.FarDistance = value;
    }
    private readonly WorldOriginRebaser rebaser;
    private readonly PlayerContinuationStore continuation;
    private readonly EntityStore entityWorld = new([RuntimeComponent]);
    private readonly EntityId playerEntity;
    private readonly CharacterControllerConfig controllerConfig;
    private readonly OnFoot onFoot;
    private readonly InWater inWater;
    private readonly BodyRecovery recovery;
    private readonly Func<double, double, double, Water.WaterSample, (double Lift, double CurrentX, double CurrentZ, float OceanShare)> waveSampler;
    private CharacterMotion motion;
    private MoveStep lastMoveStep;
    private SwimStep lastSwimStep;
    private RecoveryResult? lastRecoveryResult;
    private bool relocatedHomeOnContinue;
    private WalkGround? cachedRecoveryGround;
    private string currentPlace = PlayerRecovery.OverworldPlace;
    private ulong separateSpaceSerial;
    private bool lastSprintSwitched;
    private bool seizedSprintSwitched;
    private PlayerWorldPosition playerGlobal;
    private PlayerWorldPosition spawn;

    /// <summary>Where a new expedition starts and a defeated player returns: the world's arrival column.</summary>
    private readonly System.Numerics.Vector2 startColumn;
    private Vector3 playerLocal;
    private double controllerStepAccumulator;
    private double cameraSampleTimeSeconds;
    private ulong commandSequence;
    private bool jumpHeld;
    private bool impulseHeld;
    private bool jumpPending;
    private bool impulsePending;
    private Vector3 pendingCombatImpulse;
    private Vector3 pendingMoveShove;

    /// <summary>How much longer a climb action pressed while not holding on takes hold of a face the player reaches.</summary>
    private double takeHoldSeconds;

    /// <summary>Whether the controller stood the player on the carrier last step (#9879).</summary>
    private bool aboard;

    /// <summary>Something the player can ride, a boat (#9879); null when there is none.</summary>
    internal IPlayerCarrier? Carrier { get; set; }

    /// <summary>What the ruin's fixtures do to the player's body (#10963): a seizure's hold, a sting's numbing.</summary>
    internal PlayerHazards Hazards { get; } = new();

    /// <summary>Controller aim-assist adapter over Engine <see cref="AimAssist"/> for foes and world targets (#12728).</summary>
    internal PlayerAimAssist AimAssist { get; } = new();

    /// <summary>Supplies fresh foe and world-target candidates for controller <see cref="AimAssist"/> (#12728).</summary>
    internal Func<Vector3, Vector3, List<InteractionCandidate>>? GatherAimCandidates { get; set; }

    /// <summary>Reads whether the player's equipped weapon is currently readied for HUD/Command Radial display (#12728).</summary>
    internal Func<bool>? WeaponReadyReader { get; set; }

    /// <summary>Reads whether the player currently holds the build tool (<c>BlacksmithHammer</c>) ready (#12729).</summary>
    internal Func<bool>? BuildingToolHeldReader { get; set; }

    /// <summary>Reads whether the player currently holds a readied firearm, activating the <see cref="WanderingControls.Firearm"/> context set (#12145).</summary>
    internal Func<bool>? FirearmHeldReader { get; set; }

    /// <summary>Colliders standing in the player's session that every step meets (#10961: menders' seals across doorways); none by default.</summary>
    internal Func<SpatialSession, IReadOnlyList<CharacterObstacle>>? Barriers { get; set; }

    /// <summary>Shared <see cref="WorldsBarriers"/> (walls + shut doors) consulted by <see cref="BodyRecovery"/> (#13193).</summary>
    internal Func<WorldsBarriers>? RecoveryBarriers { get; set; }

    /// <summary>Optional game speed multiplier for load, encumbrance, or status-effect speed rules in <see cref="WanderingMoveRules"/> (#13193).</summary>
    internal Func<float>? MoveSpeedScale { get; set; }

    /// <summary>Optional game gate forbidding penetration recovery at a spot (e.g. trap or prison, #13193).</summary>
    internal Func<Spot, string?>? RefusesRecovery { get; set; }

    /// <summary>Optional per-candidate recovery permission filter (#13193).</summary>
    internal Func<Spot, Spot, RecoverySource, BodySize, string?>? RefusesRecoveryCandidate { get; set; }

    /// <summary>Optional game fallback when no bounded recovery candidate is safe (#13193).</summary>
    internal Func<RecoveryReport, Spot?>? RecoveryFallback { get; set; }

    /// <summary>Shared on-foot movement policy owning speeds, grip, stance hold/switch, shoves, and deliberate steps (#13193).</summary>
    internal OnFoot OnFoot => onFoot;

    /// <summary>Shared water movement policy owning wading, floating, swimming, diving, current ramp, and airway boundary (#13244).</summary>
    internal InWater WaterMotion => inWater;

    /// <summary>Resolved facts from the latest on-foot step (#13193).</summary>
    internal MoveStep LastMoveStep => lastMoveStep;

    /// <summary>Resolved facts from the latest water step (#13244).</summary>
    internal SwimStep LastSwimStep => lastSwimStep;

    /// <summary>Current authoritative water state (Dry, Wading, Swimming, Submerged) (#13244).</summary>
    internal WaterState WaterState => lastSwimStep.State;

    /// <summary>Whether the player is actively swimming in deep water (#13244).</summary>
    internal bool Swimming => lastSwimStep.Swimming;

    /// <summary>Whether the player is wading on foot in shallow water (#13244).</summary>
    internal bool Wading => lastSwimStep.Wading;

    /// <summary>Whether the player's airways are submerged below the hysteresis-stabilized water surface (#13244).</summary>
    internal bool AirwaysSubmerged => lastSwimStep.AirwaysSubmerged;

    /// <summary>Whether colliders at the player's current column are still loading (#13244).</summary>
    internal bool CollidersPending => CollidersPendingOverride ?? (away is null && !terrain.IsResident(playerGlobal.FloorVoxel()));

    /// <summary>Optional override simulating pending colliders so loading ground never refills air or clears water state (#13244).</summary>
    internal bool? CollidersPendingOverride { get; set; }

    /// <summary>Optional water-fact override in scene-local feet coordinates for deterministic basin/current tests (#13244).</summary>
    internal Func<Vector3, WaterFact?>? WaterFactOverride { get; set; }

    /// <summary>Optional dynamic check controlling whether the player may enter swimming (e.g. water-walking, #13244).</summary>
    internal Func<bool>? CanSwimOverride { get; set; }

    /// <summary>Optional dynamic still-water swimming speed override (m/s, #13244).</summary>
    internal Func<float>? SwimSpeedOverride { get; set; }

    /// <summary>True when startup continuation relocated a defeated or blocked player back to dry home (#13244).</summary>
    internal bool RelocatedHomeOnContinue => relocatedHomeOnContinue;

    /// <summary>Shared bounded penetration recovery owner (#13193).</summary>
    internal BodyRecovery Recovery => recovery;

    /// <summary>Outcome of the latest penetration recovery decision, or null after a healthy step (#13193).</summary>
    internal RecoveryResult? LastRecoveryResult => lastRecoveryResult;

    /// <summary>Whether the body is crouched under a low roof and waiting for headroom to stand (#13193).</summary>
    internal bool StandWaits => onFoot.StandWaits;

    /// <summary>Place key used for place-coordinate <see cref="BodyRecovery"/> spots (#13193).</summary>
    internal string CurrentPlace => currentPlace;

    /// <summary>What a step meets besides the world: the boat carrying the player, and the session's barriers.</summary>
    private ReadOnlyMemory<CharacterObstacle> Obstacles(CharacterObstacle? ride)
    {
        IReadOnlyList<CharacterObstacle> barriers = Barriers?.Invoke(Session) ?? [];
        if (barriers.Count == 0) return ride is CharacterObstacle only ? new[] { only } : ReadOnlyMemory<CharacterObstacle>.Empty;
        return ride is CharacterObstacle obstacle ? [obstacle, .. barriers] : barriers.ToArray();
    }

    /// <summary>
    /// Samples the live water fact at the player's current column using the controller's cached
    /// <see cref="TerrainWorld.WaveState"/> sampler so the per-step hot path performs zero delegate allocations (#13244 R13244-2).
    /// </summary>
    internal WaterFact SampleLiveWater(bool wasSwimming, bool leavesWater = false) =>
        water.Probe(
            Session,
            playerGlobal,
            playerLocal,
            motion.Stance,
            wasSwimming: wasSwimming,
            leavesWater: leavesWater,
            away is null ? terrain.Water : null,
            waveSampler,
            away is null ? CaveWater : SeparateWater);

    /// <summary>Whether the player stands or sits on the carrier now.</summary>
    internal bool Aboard => aboard;

    /// <summary>The player's position in the session's local frame.</summary>
    internal Vector3 LocalPosition => playerLocal;

    /// <summary>A climb action pressed while holding on, not yet acted on by a controller step: let go.</summary>
    private bool letGoPending;
    private bool started;
    private ulong updateCount;
    private ulong lastSimulationStep;
    private uint lastAdmittedStepCount;
    private uint lastControllerStepCount;
    private CharacterStepReceipt? lastStepReceipt;

    private long recoveries;
    private string lastRecovery = "none";

    /// <summary>Whether the last controller step left the player holding a climb rail.</summary>
    private bool climbHeld;

    /// <summary>Whether the last controller step left the player's head under water.</summary>
    private bool headSubmerged;
    private bool headInNativeOcean;

    /// <summary>How deep in water the last controller step left the body, from none to whole.</summary>
    private float immersion;

    /// <summary>The hits the player had taken when last heard, so each new one is heard once.</summary>
    private long hitsHeard;

    /// <summary>The separate space the player is in, and where they left the open world; null in the open world.</summary>
    private SeparateSpace? away;
    private LandscapeSampleSpace? landscapeSpace;
    private bool landscapeEntered;
    private DebugRoomSession? debugRoom;

    /// <summary>The active artificial debug room, if the player is currently inside one.</summary>
    internal DebugRoomSession? ActiveDebugRoom => debugRoom;

    /// <summary>Raised whenever the player enters, resets, or leaves a debug room (#10173).</summary>
    internal event Action<DebugRoomSession?>? DebugRoomChanged;

    /// <summary>Raised immediately before an active debug room's <see cref="SpatialSession"/> is disposed so session-scoped smoke/fire resources detach first (#12436).</summary>
    internal event Action<SpatialSession>? DebugRoomClosing;

    /// <summary>Optional HUD text provider for the active mist-sump guideline (#10173).</summary>
    internal Func<string>? GuidelineHud { get; set; }

    /// <summary>Optional HUD text provider for first-person melee combat and debug-room console prompts.</summary>
    internal Func<string>? CombatHud { get; set; }

    /// <summary>Optional handler invoked on Use (<c>KeyE</c> / controller <c>X</c>) for debug-room console buttons (#11308).</summary>
    internal Func<bool>? InteractButtonHandler { get; set; }

    /// <summary>Optional handler invoked on Use (<c>KeyE</c> / controller <c>X</c>) to talk to a faced town keeper (#11308).</summary>
    internal Func<bool>? TalkHandler { get; set; }

    /// <summary>Optional handler invoked on Use (<c>KeyE</c> / controller <c>X</c>) when aiming at a tower gate shell (#11308, #12727).</summary>
    internal Func<TerrainVoxelAddress, (bool Handled, string? Notice)>? UseGateHandler { get; set; }

    /// <summary>Optional handler invoked on Use (<c>KeyE</c> / controller <c>X</c>) to enter or leave a dungeon/cave when in reach (#11308).</summary>
    internal Func<string?>? UseDungeonHandler { get; set; }

    /// <summary>Unified world-thing Use handler wired by <see cref="CraftSurviveProduct"/> for words <c>use</c> commands (#13108).</summary>
    internal Func<(bool Handled, string? Outcome)>? UseWorldThingHandler { get; set; }

    /// <summary>Optional hook notified whenever <see cref="ClearInput"/> drops held/buffered player inputs.</summary>
    internal Action? OnInputCleared { get; set; }

    /// <summary>Shared action edge dispatcher invoked pre-step for Climb and Radial (#12727 R12727-1).</summary>
    internal Action<Rusty.Engine.Input.ActionEvent>? OnPreStepActionEdge { get; set; }

    /// <summary>Shared press-and-hold Use step backed by <see cref="RustyWorlds.Handling.UseKey"/> (#12727 R12727-1).</summary>
    internal Action<bool, float, Vector3, Vector3, Func<IReadOnlyList<UseOffer>>>? OnUseKeyStep { get; set; }

    /// <summary>Cancels any pending <see cref="RustyWorlds.Handling.UseKey"/> hold when the Use control is dropped mid-frame (#12727 R12727-6).</summary>
    internal Action? OnUseKeyCancel { get; set; }

    /// <summary>Moves selection up or down in the open multi-use hold list (#13108 R13108-2).</summary>
    internal Action<int>? OnHoldListMove { get; set; }

    /// <summary>Invoked when <see cref="WanderingControls.Pause"/> is pressed during live gameplay (#12727 R12727-1).</summary>
    internal Action? OnPauseRequested { get; set; }

    /// <summary>Current player dig tool strength for material hardness admission (#11289).</summary>
    internal float DigStrength { get; set; } = TerrainEditStrength.DefaultDig;

    /// <summary>Surface footing last resolved under the player's feet (#11275).</summary>
    internal FootingSample Footing { get; private set; } = FootingSample.Normal;

    /// <summary>External footing cues (caves, weather, chemistry) evaluated at world feet coordinates (#11275).</summary>
    internal Func<Vector3, bool, FootingSample>? ExternalFooting { get; set; }

    /// <summary>Optional reader supplying overworld weather snow-cover share (0..1) at a world position for <see cref="WalkerFootsteps"/> (#13421).</summary>
    internal Func<Vector3, float>? ExternalSnowShare { get; set; }

    /// <summary>Most recent surface-aware <see cref="Footfall"/> recorded on the live player footstep feedback path (#13421).</summary>
    internal Footfall? LastFootfall => footstepFeedback.LastFootfall;

    /// <summary>Total surface-aware footfalls recorded by <see cref="WalkerFootsteps"/> on the live player (#13421).</summary>
    internal int TotalFootfalls => footstepFeedback.TotalFootfalls;

    /// <summary>Player-facing notice from the most recent refused edit (e.g. Ancient masonry / hardness, #11289).</summary>
    internal string LastEditNotice { get; private set; } = string.Empty;

    /// <summary>Monotonic counter incremented on every edit refusal so repeated refusals re-trigger the HUD toast.</summary>
    internal long EditNoticeSequence { get; private set; }

    /// <summary>Last active gameplay input device (true = controller, false = keyboard/mouse) (#12646).</summary>
    internal bool LastGameplayOnController => input.LastGameplayOnController;

    /// <summary>Dynamic key/button label for <paramref name="action"/> on the last active gameplay device (#12646).</summary>
    internal string ActionLabel(Rusty.Engine.Input.InputAction action) =>
        input.Controls.Label(action, input.LastGameplayOnController);

    /// <summary>Dynamic key or controller button label for <paramref name="action"/> (#12646).</summary>
    internal string ActionLabel(Rusty.Engine.Input.InputAction action, bool controller) =>
        input.Controls.Label(action, controller);

    /// <summary>Applies Engine look, stick, and deadzone choices from <see cref="Rusty.Engine.Options.PlayerOptions.Look"/> (#12646).</summary>
    internal void ApplyLookOptions(PlayerLookReadout look) => input.ApplyLookOptions(look);

    /// <summary>Republishes player UI facts (e.g. after key rebinding in options while paused) (#12646).</summary>
    internal void RefreshPublishedState() => ui.PublishPlayer(ToUiFacts());
    /// <summary>Horizontal speed on the ground from the latest character step (m/s).</summary>
    internal Vector3 Velocity => motion.ControlledVelocity;

    /// <summary>The Engine spatial service used by this controller (shared with unified action sight).</summary>
    internal ISpatialService Spatial => engine.Spatial;

    /// <summary>The session the player stands in: a separate space's, or the open world's.</summary>
    internal SpatialSession Session => away?.Session ?? terrain.Session;
    private Vector3 lastUpdatePositionBefore;
    private Vector3 lastUpdatePositionAfter;
    private TerrainWorldEditResult? lastTerrainEdit;

    /// <summary>
    /// Building with pieces (#9729): offered each place or clear before the terrain, steered by the
    /// view each update, and colliding with the player's step. Null builds terrain only.
    /// </summary>
    internal Building.BuildPieceModule? Pieces { get; set; }

    /// <summary>
    /// The world's bounds (#9817): which side of them a world point (x, z) lies on. A walk in the open
    /// world that ends past them is undone, holding the player at the line, and <see cref="TurnedBack"/>
    /// says at which bound and when. Null for a world without bounds.
    /// </summary>
    internal Func<double, double, BoundSide>? Bound { get; set; }

    /// <summary>The bound the player was last turned back at and the step it happened; null if never.</summary>
    internal (BoundSide Side, long Step)? TurnedBack { get; private set; }

    /// <summary>How many times the player has been turned back at a bound.</summary>
    internal long TurnBacks { get; private set; }

    /// <summary>Where the player last stood inside the bounds in the open world; null until they have.</summary>
    private PlayerWorldPosition? lastInBounds;

    internal PlayerController(IEngineContext engine, TerrainWorld terrain, WorldFrame frame, ProductStore store, ProductUiPublisher ui, Cues cues,
        System.Numerics.Vector2? start = null, PlayerInputState? sharedInput = null)
    {
        startColumn = start ?? PlayerConstants.SpawnColumn;
        this.ui = ui ?? throw new ArgumentNullException(nameof(ui));
        this.cues = cues ?? throw new ArgumentNullException(nameof(cues));
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        ArgumentNullException.ThrowIfNull(frame);
        this.frame = frame;
        footstepFeedback = new PlayerFootstepFeedback(ClassifyPlayerFootstepSurface);
        ownsInput = sharedInput is null;
        input = sharedInput ?? new PlayerInputState(engine);
        input.Reset();
        water = new PlayerWaterProbe(engine);
        waveSampler = this.terrain.WaveState;
        climb = new PlayerClimbProbe(engine);
        camera = new PlayerCamera(engine);
        stickHelpDelegate = AssistStickLookRadians;
        this.terrain.Edited += OnTerrainEdited;
        rebaser = new WorldOriginRebaser(engine, frame);
        continuation = new PlayerContinuationStore(engine, store, terrain.SaveIdentity, Vitals.MaximumHealth);
        controllerConfig = PlayerBody.Configure(engine.Spatial.DefaultCharacterControllerConfig());
        // A boat carries whoever stands on it, turning them with it (#9879).
        controllerConfig = controllerConfig with { Platform = controllerConfig.Platform with { CarryTranslation = true, CarryRotation = true } };
        onFoot = PlayerMovement.Create(
            canSprint: () => Stamina.CanSprint && Hazards.SeizedBy is null,
            speedScale: () => MoveSpeedScale?.Invoke() ?? 1f);
        inWater = PlayerSwimming.Create(
            attributes: () => Sheet.Attributes,
            canSwim: () => CanSwimOverride?.Invoke() ?? true,
            swimSpeed: () => SwimSpeedOverride?.Invoke() ?? PlayerConstants.WaterSpeed);
        recovery = PlayerRecovery.Create(
            refusesRecovery: spot => RefusesRecovery?.Invoke(spot),
            refusesCandidate: (current, candidate, source, body) =>
                away is null && Bound is { } bound && bound(candidate.Feet.X, candidate.Feet.Z) != BoundSide.Open
                    ? "Candidate lies outside world bounds."
                    : RefusesRecoveryCandidate?.Invoke(current, candidate, source, body),
            fallback: report => RecoveryFallback?.Invoke(report),
            places: new PlayerRecovery.ConnectedPlaceRules(() => RecoveryPlaces));
        playerGlobal = PlayerWorldPosition.FromWorld(startColumn.X, 0d, startColumn.Y);
        playerEntity = entityWorld.Create();
        PublishRuntimeComponent();
    }

    private static LookState StartingLook => new(
        Angles.ToRadians(PlayerConstants.InitialYawDegrees),
        Angles.ToRadians(PlayerConstants.InitialPitchDegrees));

    /// <summary>Underlying input state wrapping <see cref="Rusty.Engine.Input.PlayerControls"/> (#12727).</summary>
    internal PlayerInputState InputState => input;

    /// <summary>The latest consumed input frame.</summary>
    internal PlayerInputFrame LastInputFrame => input.LastFrame;

    /// <summary>A press-only primary strike/dig request for this update, for the systems that act on it.</summary>
    internal bool AttackRequested => input.LastFrame.PrimaryPressed;

    /// <summary>A press-only primary action request for this update.</summary>
    internal bool PrimaryClickRequested => input.LastFrame.PrimaryPressed;

    /// <summary>True while the player holds the secondary aim control (Aim Down Sights on readied firearms).</summary>
    internal bool SecondaryHeld => input.LastFrame.SecondaryHeld;

    /// <summary>A press-only request (<c>KeyV</c>) to ready or put away the equipped weapon for unobstructed travel (#11308).</summary>
    internal bool ReadyWeaponToggleRequested => input.LastFrame.ReadyWeaponToggleRequested;

    /// <summary>Whether the player pressed the cast key this update (#10529).</summary>
    internal bool CastRequested => input.LastFrame.CastRequested;

    /// <summary>Whether the player pressed a Command Radial control (<c>KeyX</c>, Middle-Click, Y, Select) this update.</summary>
    internal bool RadialRequested => input.LastFrame.RadialRequested;

    /// <summary>This update's hotbar requests: a slot picked by number (-1 for none), steps along it, and a use of what it holds (<c>KeyR</c> / D-pad Up).</summary>
    internal (int Pick, int Steps, bool Use) HotbarRequests => (input.LastFrame.HotbarPick, input.LastFrame.HotbarSteps, input.LastFrame.HotbarUseRequested);

    /// <summary>Switches <see cref="PlayerInputState"/> into or out of the <see cref="WanderingControls.MenuOpen"/> context set (#12727 R12727-1).</summary>
    internal void SetMenuContext(bool menuOpen) =>
        input.SetLiveSet(menuOpen ? WanderingControls.MenuOpen : WanderingControls.LiveSetFor(
            menuOpen: false,
            inCombatLab: debugRoom?.Spec.Id == DebugRoomCatalog.CombatLabId,
            aiming: AimingThroughSights,
            climbing: climbHeld,
            aboard: aboard,
            swimming: Swimming,
            building: BuildingToolHeldReader?.Invoke() == true,
            firearm: FirearmHeldReader?.Invoke() == true));

    /// <summary>
    /// Consumes input strictly under the <see cref="WanderingControls.MenuOpen"/> context set (where only
    /// <see cref="WanderingControls.Pause"/> is live and play controls such as Radial are inactive).
    /// Routes through shared <see cref="StickControl"/> so screen-focus latches stay live.
    /// Returns true if <see cref="WanderingControls.Pause"/> was pressed this update.
    /// </summary>
    internal bool ConsumeMenuControls(ReadOnlySpan<ProductInputEvent> events, float hostSeconds = 0f, bool worldHeld = true)
    {
        input.SetLiveSet(WanderingControls.MenuOpen);
        input.ConsumeNonWorld(events, hostSeconds, worldHeld: worldHeld);
        return input.Controls.Pressed(WanderingControls.Pause);
    }

    internal EntityStore EntityStore => entityWorld;

    /// <summary>The player's health and defeat; creatures strike through it.</summary>
    internal PlayerVitals Vitals { get; } = new(CharacterSheet.Starting.Derived.MaximumHealth);

    /// <summary>What the player has earned.</summary>
    internal PlayerProgress Progress { get; } = new();

    /// <summary>What the player's climbs spend.</summary>
    internal PlayerStamina Stamina { get; } = new(CharacterSheet.Starting.Derived.MaximumStamina);

    /// <summary>Armour points and guard evasion granted by currently equipped gear (#11804).</summary>
    internal int EquippedArmour { get; set; }
    internal int EquippedGuardBonus { get; set; }

    /// <summary>The player's character as the rules see it, at the level and equipment they have reached.</summary>
    internal CharacterSheet Sheet => CharacterSheet.Starting with
    {
        Level = Progress.Level,
        ArmourPoints = EquippedArmour,
        GuardBonus = EquippedGuardBonus,
    };

    /// <summary>The Engine step the latest update brought the player to.</summary>
    internal long CurrentStep { get; private set; }

    /// <summary>The centre of the player's capsule, in world coordinates.</summary>
    internal Vector3 WorldPosition => playerGlobal.ToWorldVector();

    private BodySize CurrentBodySize => new(controllerConfig.Shape.Radius, PlayerBody.Height(motion.Stance));

    internal Vector3 WorldEyePosition => camera.EyesFromCentre(WorldPosition, CurrentBodySize, motion.Stance);

    /// <summary>Where the player's capsule meets the ground, in world coordinates.</summary>
    /// <summary>Whether the player stands on the ground (not falling, jumping or swimming).</summary>
    internal bool Grounded => motion.Grounded;

    internal bool Wedged => motion.Wedged;

    internal Vector3 WorldFeetPosition => WorldPosition - (Vector3.UnitY * (PlayerBody.Height(motion.Stance) / 2f));

    internal void Start()
    {
        if (started)
        {
            return;
        }

        WorldOriginReadout origin = engine.WorldOrigin.Read(new WorldOriginReadRequest(terrain.Session));
        frame.Observe(origin);

        // Home is whatever ground the generator put under the spawn column, so a generator change
        // can never start the player inside the terrain. A saved session continues where it ended
        // when the player still fits there, and from home when they do not.
        spawn = StandingAt(startColumn.X, terrain.GroundAt(startColumn.X, startColumn.Y), startColumn.Y);
        playerGlobal = spawn;
        relocatedHomeOnContinue = false;
        OnFootState? restoredFoot = null;
        RecoveryState? restoredRecovery = null;
        WaterSaveState? restoredWater = null;
        LookState initialLook = StartingLook;
        if (continuation.Restore() is PlayerContinuation saved)
        {
            (restoredFoot, restoredRecovery, restoredWater, LookState? savedLook) = Continue(saved);
            if (savedLook is LookState keptLook)
                initialLook = keptLook;
        }

        playerLocal = playerGlobal.ToLocal(origin);
        if (WorldOriginRebaser.IsNeeded(playerLocal))
        {
            playerLocal = rebaser.Rebase(terrain.Session, playerGlobal, playerLocal);
        }

        currentPlace = PlayerRecovery.OverworldPlace;
        CharacterStance initialStance = restoredFoot?.Stance ?? CharacterStance.Standing;
        motion = PlayerBody.AtRest(playerLocal, initialStance);
        if (restoredFoot is OnFootState footState)
        {
            onFoot.Restore(footState);
        }
        else
        {
            onFoot.Place(CharacterStance.Standing);
        }

        if (restoredRecovery is RecoveryState recoveryState)
        {
            recovery.Restore(recoveryState);
        }
        else
        {
            recovery.Invalidate();
        }

        if (restoredWater is WaterSaveState waterState)
        {
            inWater.Restore(waterState);
            bool swimmingRestored = waterState.Swimming || waterState.State == WaterState.Swimming;
            bool submergedRestored = waterState.AirwaysSubmerged || waterState.State == WaterState.Submerged;
            lastSwimStep = new SwimStep
            {
                State = waterState.State,
                FeetWet = waterState.State != WaterState.Dry,
                Wading = !swimmingRestored && waterState.State is WaterState.Wading or WaterState.Submerged,
                Swimming = swimmingRestored,
                AirwaysSubmerged = submergedRestored,
                CurrentExposure = inWater.CurrentExposure,
                CurrentShare = inWater.CurrentShare,
            };
            headSubmerged = submergedRestored;
        }
        else
        {
            inWater.Place();
            lastSwimStep = default;
            headSubmerged = false;
        }

        lastMoveStep = default;
        lastRecoveryResult = null;
        seizedSprintSwitched = false;
        climbHeld = false;
        closedBoxCount = 0;
        closedBoxWriteCursor = 0;
        lastObservedPiecesRevision = Pieces?.Set.Revision ?? -1L;
        bodyMotion.Cut();
        camera.Create(EyePosition(), initialLook, input.FpsInput, updateCount);
        terrain.SynchronizeAround(playerGlobal.FloorVoxel());
        ui.PublishPlayer(ToUiFacts());
        PublishRuntimeComponent();
        started = true;
    }

    internal void Update(ProductUpdate update)
    {
        long updateStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        EnsureStarted();
        updateCount = checked(updateCount + 1UL);
        ProductStep step = ProductStep.From(update.Facts);
        CurrentStep = step.Step;
        ArriveIfReady();
        if (landscapeSpace is { } studySpace && !landscapeEntered)
        {
            if (away is not null) { studySpace.Dispose(); landscapeSpace = null; }
            else
            {
                studySpace.Advance();
                if (studySpace.Loaded)
                {
                    EnterSeparateSpace(studySpace.Session, studySpace.Arrival);
                    camera.Place(new LookState(0f, Modules.WorldGen.LandscapeStudies.ArrivalPitch));
                    bodyMotion.Cut();
                    landscapeEntered = true;
                }
            }
        }
        if (Vitals.TryRespawn(step.Step))
        {
            // A defeated player comes back where they started, outside the ring creatures spawn
            // at, rather than inside the reach of whatever defeated them.
            MoveHome();
            Stamina.Refill(Sheet.Derived.MaximumStamina);
        }

        // Whatever hurt the player last update - a creature, hunger, drowning - is heard now.
        if (Vitals.HitsTaken > hitsHeard)
        {
            cues.Raise(Cue.Hurt);
            if (!blowHurtTriggeredThisUpdate)
            {
                bodyMotion.Trigger(new BlowCue(BlowOutcome.Hurt, RustyWorlds.Actors.Hands.None, -Vector3.UnitZ, Weight: 0.9f));
            }
        }

        blowHurtTriggeredThisUpdate = false;
        hitsHeard = Vitals.HitsTaken;
        lastSimulationStep = update.Facts.SimulationStep;
        lastAdmittedStepCount = update.Facts.AdmittedStepCount;
        cameraSampleTimeSeconds = step.Step * step.FixedDeltaSeconds;
        diagnostics.Capture(update.Input, updateCount);
        lastUpdatePositionBefore = playerLocal;
        bool buildingHeld = BuildingToolHeldReader?.Invoke() == true;
        bool firearmHeld = FirearmHeldReader?.Invoke() == true;
        Pieces?.SyncHeldBuildTool(buildingHeld && away is null);
        input.SetLiveSet(WanderingControls.LiveSetFor(
            menuOpen: false,
            inCombatLab: debugRoom?.Spec.Id == DebugRoomCatalog.CombatLabId,
            aiming: AimingThroughSights,
            climbing: climbHeld,
            aboard: aboard,
            swimming: Swimming,
            building: buildingHeld,
            firearm: firearmHeld));
        // Real host-frame delta drives right-stick look so controller turning never freezes during zero-step
        // waiting frames (falls back to simulation step elapsed seconds in deterministic manual-step tests, #12728, #13264).
        double hostSeconds = update.Facts.HostElapsedSeconds;
        float lookDeltaSeconds = hostSeconds > 0d
            ? (float)Math.Min(hostSeconds, PlayerConstants.MaximumLookStepSeconds)
            : (float)step.ElapsedSeconds;
        bool worldHeld = update.Facts.AdmittedStepCount == 0;
        PlayerInputFrame frame = input.Consume(update.Input, lookDeltaSeconds, fineAim: AimingThroughSights, worldHeld: worldHeld);
        SyncOnFootInput(update.Input);
        StickFrame stickFrame = input.LastStickFrame;
        if (stickFrame.PointerDelta != Vector2.Zero)
            AimAssist.Clear();
        camera.View.ApplyLook(
            input.FpsInput,
            in stickFrame,
            stickFrame.IntervalConsumed,
            stickHelpDelegate,
            frame.PlanarIntent != Vector2.Zero);
        Vector3 lookForward = camera.Forward;
        Vector3 lookRight = new(MathF.Cos(camera.Look.YawRadians), 0f, MathF.Sin(camera.Look.YawRadians));

        // Sub-step jump fix (#12727): JumpPressed captures a press+release within the same frame so quick taps are never lost.
        jumpPending |= frame.JumpPressed || (frame.JumpHeld && !jumpHeld);
        impulsePending |= frame.ImpulsePressed || (frame.ImpulseHeld && !impulseHeld);

        // Route Pause, Radial, Use, and Climb through shared WanderingControls / WanderingActions before movement
        // (#12727 R12727-1, R12727-6), preserving every ordered transition when Pressed and Released arrive in one update.
        if (input.Controls.Pressed(WanderingControls.Pause) && OnPauseRequested is not null)
        {
            OnPauseRequested();
            return;
        }

        foreach (Rusty.Engine.Input.ActionEvent ev in input.Happened)
        {
            if (ev.Edge == Rusty.Engine.Input.ActionEdge.Pressed
                && (ev.Action == WanderingControls.Radial || ev.Action == WanderingControls.RadialSelect)
                && OnPreStepActionEdge is not null)
            {
                OnPreStepActionEdge(ev);
                return;
            }
        }

        // Use what you face (KeyE / controller X, #11308): driven through the real RustyWorlds.Handling.UseKey inside WanderingActions.
        // Deliver hold-list selection steps before UseKey release edges so choosing a second action and releasing in one update executes the chosen item (#13108 R13108-2).
        if (frame.HoldListSteps != 0)
        {
            OnHoldListMove?.Invoke(frame.HoldListSteps);
        }

        // Deliver ordered transitions from Happened (advancing hold time at most once per update) so same-update Pressed+Released taps act once and leave no hold (R12727-6).
        float stepDt = checked((float)step.ElapsedSeconds);
        Vector3 eyePos = EyePosition();
        if (OnUseKeyStep is not null)
        {
            bool sawUseEdge = false;
            bool useTimeAdvanced = false;
            foreach (Rusty.Engine.Input.ActionEvent ev in input.Happened)
            {
                if (ev.Action != WanderingControls.Use)
                    continue;
                sawUseEdge = true;
                if (ev.Edge == Rusty.Engine.Input.ActionEdge.Pressed)
                {
                    float edgeDt = frame.UseHeld && !useTimeAdvanced ? stepDt : 0f;
                    useTimeAdvanced |= edgeDt > 0f;
                    OnUseKeyStep(true, edgeDt, eyePos, lookForward, GatherUseOffers);
                }
                else if (ev.Edge == Rusty.Engine.Input.ActionEdge.Released)
                {
                    float edgeDt = !useTimeAdvanced ? stepDt : 0f;
                    useTimeAdvanced = true;
                    OnUseKeyStep(false, edgeDt, eyePos, lookForward, GatherUseOffers);
                }
                else if (ev.Edge == Rusty.Engine.Input.ActionEdge.Dropped)
                {
                    OnUseKeyCancel?.Invoke();
                    OnUseKeyStep(false, 0f, eyePos, lookForward, GatherUseOffers);
                }
            }

            if (!sawUseEdge)
            {
                OnUseKeyStep(frame.UseHeld, stepDt, eyePos, lookForward, GatherUseOffers);
            }
        }
        else if (frame.UseRequested)
        {
            UseFacedNow();
        }

        // Climb (KeyF / D-pad Left, #11308): deliver every ordered edge through shared WanderingActions pre-step
        // so same-update Pressed+Released taps act once and leave no lingering hold (R12727-6).
        if (OnPreStepActionEdge is not null)
        {
            foreach (Rusty.Engine.Input.ActionEvent ev in input.Happened)
            {
                if (ev.Action == WanderingControls.Climb)
                {
                    OnPreStepActionEdge(ev);
                }
            }
        }
        else if (frame.ClimbRequested)
        {
            RequestClimb();
        }

        jumpHeld = frame.JumpHeld;
        impulseHeld = frame.ImpulseHeld;
        long stepping = System.Diagnostics.Stopwatch.GetTimestamp();
        StepCharacter(frame, lookForward, lookRight, step.ElapsedSeconds);
        long stepped = System.Diagnostics.Stopwatch.GetTimestamp();
        lastUpdatePositionAfter = playerLocal;
        diagnostics.RecordMovement(updateCount, frame, lastControllerStepCount, lastStepReceipt,
            lastUpdatePositionBefore, lastUpdatePositionAfter);
        if (away is null) HoldInBounds(step.Step);

        if (away is null && WorldOriginRebaser.IsNeeded(playerLocal))
        {
            Vector3 before = playerLocal;
            playerLocal = rebaser.Rebase(terrain.Session, playerGlobal, playerLocal);
            Vector3 shift = playerLocal - before;
            motion = motion.Rebased(shift) with
            {
                CollisionWorldHash = PlayerConstants.UninitializedCollisionWorldHash,
            };
            onFoot.MoveOrigin(shift);
            inWater.MoveOrigin(shift);
            footstepFeedback.MoveOrigin(shift);
            camera.MoveOrigin();
            bodyMotion.MoveOrigin();
        }

        long syncing = System.Diagnostics.Stopwatch.GetTimestamp();
        if (away is null)
        {
            terrain.SynchronizeAround(playerGlobal.FloorVoxel());
        }

        // Keep debug-activated build piece preview synced with view; prototype keyboard/mouse build toggles are retired (#12727).
        Pieces?.Steer(EyePosition(), lookForward, 0, 0, toggleMode: false, active: away is null);

        long publishing = System.Diagnostics.Stopwatch.GetTimestamp();
        PublishCamera(worldHeld: worldHeld);
        ui.PublishPlayer(ToUiFacts());
        PublishRuntimeComponent();
        if (!AutosaveManaged)
            continuation.SaveIfDue(step.Step, Continuation());
        long done = System.Diagnostics.Stopwatch.GetTimestamp();
        static double Ms(long from, long to) => System.Diagnostics.Stopwatch.GetElapsedTime(from, to).TotalMilliseconds;
        LastTiming = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"playerParts(before={Ms(updateStarted, stepping):F1} step={Ms(stepping, stepped):F1} rebase={Ms(stepped, syncing):F1} sync+edit={Ms(syncing, publishing):F1} publish={Ms(publishing, done):F1})");
    }

    /// <summary>Where the last update's time went (#10907): before the step, the character's step, the rebase, the terrain, publishing.</summary>
    internal string LastTiming { get; private set; } = "";


    /// <summary>The player's facts for playtest observation: pose, vitals and how much input arrived.</summary>
    internal PlayerObservation Observe() => new(
        WorldFeetPosition,
        Angles.ToDegrees(camera.Look.YawRadians),
        Angles.ToDegrees(camera.Look.PitchRadians),
        motion.Grounded,
        motion.Stance == CharacterStance.Crouched,
        Vitals.State.Health,
        Vitals.MaximumHealth,
        Progress.Level,
        diagnostics.TotalKeys,
        updateCount);

    /// <summary>
    /// Transitions stick/pointer focus ownership through shared <see cref="StickControl.SetFocus"/> (#13264),
    /// releasing held triggers/buffered early presses via <see cref="Presses.Lose"/> and maintaining independent
    /// two-way post-deadzone latches across <c>World &lt;-&gt; Screen</c> transitions.
    /// </summary>
    internal void SetControlFocus(ControlFocus focus, Presses? presses = null, string? ownerName = null)
    {
        bool leavingWorld = input.Focus == ControlFocus.World && focus != ControlFocus.World;
        input.SetFocus(focus, presses, ownerName);
        if (focus != ControlFocus.World)
        {
            jumpPending = false;
            impulsePending = false;
            jumpHeld = false;
            impulseHeld = false;
            letGoPending = false;
            onFoot.ReleaseInput();
            seizedSprintSwitched = false;
            lastMoveStep = default;
            if (leavingWorld && !string.Equals(ownerName, "use-menu", StringComparison.Ordinal))
                OnInputCleared?.Invoke();
        }
    }

    /// <summary>
    /// Consumes input while focus is non-world (<see cref="ControlFocus.Screen"/>, <see cref="ControlFocus.ExternalView"/>,
    /// or <see cref="ControlFocus.Suspended"/>) so <see cref="StickControl"/> tracks live post-deadzone stick deflections
    /// and updates two-way latches without leaking world movement or look (#13264).
    /// </summary>
    internal StickFrame ConsumeNonWorldInput(ReadOnlySpan<ProductInputEvent> events, float hostSeconds, bool worldHeld = false) =>
        input.ConsumeNonWorld(events, hostSeconds, worldHeld);

    /// <summary>
    /// Updates camera look from mouse and controller right-stick using real host-frame seconds while world
    /// simulation time is paused, clearing gameplay holds/buffers while preserving sustained look axes (#12728 R12728-1, #13264).
    /// </summary>
    internal void LookWhileWorldPaused(ProductUpdate update)
    {
        EnsureStarted();
        jumpPending = false;
        impulsePending = false;
        jumpHeld = false;
        impulseHeld = false;
        letGoPending = false;
        onFoot.ReleaseInput();
        seizedSprintSwitched = false;
        OnInputCleared?.Invoke();

        if (input.Focus != ControlFocus.World)
            input.SetFocus(ControlFocus.World);
        double hostSeconds = update.Facts.HostElapsedSeconds;
        float lookDeltaSeconds = hostSeconds > 0d
            ? (float)Math.Min(hostSeconds, PlayerConstants.MaximumLookStepSeconds)
            : 0f;
        _ = input.ConsumeLookOnly(update.Input, lookDeltaSeconds, fineAim: AimingThroughSights);
        StickFrame sf = input.LastStickFrame;
        if (sf.PointerDelta != Vector2.Zero || sf.StickLookRadians != Vector2.Zero)
        {
            if (sf.PointerDelta != Vector2.Zero)
                AimAssist.Clear();
            camera.View.ApplyLook(input.FpsInput, in sf, sf.IntervalConsumed, stickHelped: null, moving: false);
            PublishCamera(worldHeld: true);
            PublishRuntimeComponent();
        }
        HoldResidency();
    }

    /// <summary>
    /// Returns the shot/strike aim direction, applying Engine <see cref="AimAssist.CorrectShot"/> when the
    /// controller is active and aim help is above 0% (#12728).
    /// </summary>
    internal Vector3 ResolveShotAim(Vector3 rawDirection)
    {
        if (!LastGameplayOnController || AimAssist.Strength <= 0f || GatherAimCandidates is null)
        {
            return rawDirection.LengthSquared() > 1e-6f ? Vector3.Normalize(rawDirection) : -Vector3.UnitZ;
        }

        List<InteractionCandidate> candidates = GatherAimCandidates(WorldEyePosition, rawDirection);
        return AimAssist.CorrectShot(
            WorldEyePosition,
            rawDirection,
            AimingThroughSights,
            onController: true,
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(candidates));
    }

    private Vector2 AssistStickLookRadians(Vector2 stickByRadians, float hostSeconds, bool moving)
    {
        if (AimAssist.Strength <= 0f || GatherAimCandidates is null || hostSeconds <= 0f)
        {
            return stickByRadians;
        }

        Vector3 eyeWorld = WorldEyePosition;
        Vector3 forward = camera.Forward;
        List<InteractionCandidate> candidates = GatherAimCandidates(eyeWorld, forward);
        return AimAssist.AssistLookRadians(
            eyeWorld,
            forward,
            stickByRadians,
            hostSeconds,
            AimingThroughSights,
            active: true,
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(candidates));
    }

    /// <summary>Turns the view by degrees through the product's own look rules, without stepping anything.</summary>
    internal void LookBy(double yawDegrees, double pitchDegrees)
    {
        EnsureStarted();
        camera.View.LookBy(yawDegrees, pitchDegrees, input.FpsInput.Config.PointerLookConfig);
        PublishCamera(worldHeld: true);
        PublishRuntimeComponent();
    }

    /// <summary>Assisted, for captures (#10889): faces a heading and pitch outright (radians; yaw 0 looks toward -z, a quarter turn toward +x).</summary>
    internal void LookTo(double yawRadians, double pitchRadians)
    {
        EnsureStarted();
        camera.SetLook(new LookState((float)yawRadians, (float)pitchRadians));
        PublishCamera(worldHeld: true);
        PublishRuntimeComponent();
    }

    /// <summary>Whether the player's head is under water, as the last controller step found it.</summary>
    internal bool HeadSubmerged => headSubmerged;

    /// <summary>Whether the submerged view is owned by <c>engine.Ocean</c>'s native underwater pass (skip legacy murk veil, #12715).</summary>
    internal bool HeadInNativeOcean => headInNativeOcean;

    /// <summary>Whether the player's feet or body are in water (wading, swimming, or submerged) at the last controller step (#13244).</summary>
    internal bool InWater => lastSwimStep.FeetWet;

    /// <summary>Whether the player is actively sprinting on foot (respecting stamina, hazards, crouch, wall blocks, and step-aside modes).</summary>
    internal bool Sprinting => onFoot.SprintOn
        && input.LastFrame.PlanarIntent != Vector2.Zero
        && !Crouched
        && Stamina.CanSprint
        && Hazards.SeizedBy is null
        && !lastMoveStep.SteppedAside
        && (motion.Grounded ? lastMoveStep.Sprinting : !lastMoveStep.Blocked);

    internal bool Crouched => motion.Stance == CharacterStance.Crouched;

    /// <summary>What the player's body has done that can be heard since the creatures last asked (#10985: fog foes hunt by sound).</summary>
    private BodySound heardSinceTaken;

    /// <summary>Hands over what the body did that can be heard since the last call, and starts afresh.</summary>
    internal BodySound TakeBodySounds()
    {
        BodySound taken = heardSinceTaken;
        heardSinceTaken = BodySound.None;
        return taken;
    }

    /// <summary>Authoritative unit gaze direction in world/scene axes (unaffected by purely visual eye motion, #13264).</summary>
    internal Vector3 AimForward => camera.Forward;

    /// <summary>The player's eyes in the session's local frame.</summary>
    internal Vector3 LocalEyePosition => EyePosition();

    /// <summary>The player's feet in the session's local frame.</summary>
    internal Vector3 LocalFeetPosition => away is not null ? WorldFeetPosition : frame.ToLocal(WorldFeetPosition);

    /// <summary>A point some metres in front of the player's eyes, along where they look, in the session's local frame.</summary>
    internal Vector3 LocalAhead(float metres) => EyePosition() + (camera.Forward * metres);

    /// <summary>What the player is aiming at now, within edit reach. Nothing in a dungeon is aimed at: it is not built on.</summary>
    internal TerrainPick Aim() => Aim(TerrainConstants.EditReach);

    /// <summary>What the player is aiming at now, within <paramref name="reach"/> metres, optionally along a plain direction override.</summary>
    internal TerrainPick Aim(double reach, Vector3? directionOverride = null)
    {
        EnsureStarted();
        Vector3 dir = directionOverride ?? camera.Forward;
        if (dir == Vector3.Zero)
            return TerrainPick.Missed(TerrainPickOutcome.CastMiss);
        if (debugRoom is DebugRoomSession room)
            return room.AllowEditing ? room.PickFromView(EyePosition(), dir, reach) : TerrainPick.Missed(TerrainPickOutcome.CastMiss);
        return away is not null
            ? TerrainPick.Missed(TerrainPickOutcome.CastMiss)
            : terrain.PickFromView(EyePosition(), dir, reach);
    }

    /// <summary>Resolves a plain direction word (<c>ahead</c>, <c>down</c>, <c>up</c>, <c>left</c>, <c>right</c>, <c>here</c>) to a unit aim vector.</summary>
    internal Vector3 ResolveDirection(string word)
    {
        Vector3 forward = camera.Forward;
        Vector3 flatForward = new(forward.X, 0f, forward.Z);
        if (flatForward.LengthSquared() < 1e-4f)
            flatForward = -Vector3.UnitZ;
        else
            flatForward = Vector3.Normalize(flatForward);
        Vector3 right = Vector3.Normalize(Vector3.Cross(flatForward, Vector3.UnitY));

        return word.ToLowerInvariant() switch
        {
            "down" or "here" => -Vector3.UnitY,
            "up" => Vector3.UnitY,
            "left" => -right,
            "right" => right,
            _ => forward,
        };
    }

    /// <summary>Whether there is a diggable terrain surface within reach along the current view or <paramref name="directionOverride"/>.</summary>
    internal bool HasDigTarget(Vector3? directionOverride = null)
    {
        EnsureStarted();
        Vector3 dir = directionOverride ?? camera.Forward;
        if (debugRoom is DebugRoomSession room)
            return room.AllowEditing && room.PickFromView(EyePosition(), dir, TerrainConstants.EditReach).Outcome == TerrainPickOutcome.Picked;
        if (away is not null)
            return false;
        return terrain.PickFromView(EyePosition(), dir, TerrainConstants.EditReach).Outcome == TerrainPickOutcome.Picked;
    }

    /// <summary>Digs a single voxel along the player's view (or <paramref name="directionOverride"/>) at the pickaxe's strike window (#12727).</summary>
    internal TerrainWorldEditResult DigAimed(Vector3? directionOverride = null)
    {
        EnsureStarted();
        Vector3 dir = directionOverride ?? camera.Forward;
        if (dir == Vector3.Zero)
            return TerrainWorldEditResult.CastMiss;

        if (debugRoom is DebugRoomSession activeRoom && activeRoom.AllowEditing)
        {
            lastTerrainEdit = activeRoom.TryEditFromView(
                EyePosition(),
                dir,
                TerrainEditKind.Clear,
                PlayerConstants.PlaceMaterial,
                PlayerConstants.MinimumBrushRadius,
                DigStrength,
                OverlapsVoxel);
            NoteTerrainEditOutcome(lastTerrainEdit);
            return lastTerrainEdit;
        }

        if (away is not null)
            return TerrainWorldEditResult.CastMiss;

        lastTerrainEdit = terrain.TryEditFromView(
            EyePosition(),
            dir,
            TerrainEditKind.Clear,
            PlayerConstants.PlaceMaterial,
            PlayerConstants.MinimumBrushRadius,
            OverlapsVoxel,
            DigStrength);
        NoteTerrainEditOutcome(lastTerrainEdit);
        return lastTerrainEdit;
    }

    /// <summary>Starts or releases a wall climb (<c>KeyF</c> / D-pad Left, #9143, #11308).</summary>
    internal void RequestClimb()
    {
        if (climbHeld)
        {
            letGoPending = true;
        }
        else
        {
            takeHoldSeconds = PlayerConstants.TakeHoldWindowSeconds;
        }
    }

    /// <summary>Queues a wall-safe directional knockback impulse (m/s) that decays naturally across steps (#13109, #13193).</summary>
    internal void ApplyCombatKnockback(Vector3 velocityDelta)
    {
        pendingCombatImpulse += new Vector3(velocityDelta.X, 0f, velocityDelta.Z);
    }

    /// <summary>Queues a one-step planar shove in metres (such as from <see cref="RustyWorlds.Actors.Doing.Goes"/>), swept once and never fed into the next step (#13193).</summary>
    internal void ApplyShove(Vector3 displacementMetres)
    {
        Vector3 planar = new(displacementMetres.X, 0f, displacementMetres.Z);
        if (planar.LengthSquared() > 1e-10f)
        {
            pendingMoveShove += planar;
        }
    }

    /// <summary>Invokes world Use (<c>KeyE</c> / controller <c>X</c>) immediately as a single tap (for words commands and tests).</summary>
    internal string? UseFacedNow()
    {
        if (UseWorldThingHandler is { } worldHandler)
        {
            (bool handled, string? worldOutcome) = worldHandler();
            if (handled)
            {
                if (!string.IsNullOrEmpty(worldOutcome))
                    PublishNotice(worldOutcome);
                return worldOutcome;
            }
        }

        IReadOnlyList<UseOffer> offers = GatherUseOffers();
        if (offers.Count == 0)
            return "Nothing in front of you to use.";
        string? notice = offers[0].Run();
        if (!string.IsNullOrEmpty(notice))
            PublishNotice(notice);
        return notice;
    }

    internal IReadOnlyList<UseOffer> GatherUseOffers()
    {
        List<UseOffer> offers = [];
        if (!climbHeld && InteractButtonHandler is { } buttonHandler)
        {
            // Focused debug-room console button takes first priority when aimed at.
            if (debugRoom is DebugRoomSession room && room.Blueprint.Buttons.Count > 0
                && room.FocusedButton(WorldFeetPosition, WorldEyePosition, camera.Forward) is not null)
            {
                offers.Add(new UseOffer("button", "Press console button", () =>
                {
                    buttonHandler();
                    return null;
                }));
                return offers;
            }
        }

        if (!climbHeld && away is null && TalkHandler is { } talkHandler)
        {
            offers.Add(new UseOffer("talk", "Talk", () =>
            {
                if (talkHandler()) return null;
                return TryUseSecondaryTargets();
            }));
            return offers;
        }

        offers.Add(new UseOffer("world", "Use", TryUseSecondaryTargets));
        return offers;
    }

    private string? TryUseSecondaryTargets()
    {
        // 1. Tower gate shell (opened from inside an underway tower; refused from outside; never opened by dig, #11308, #12727).
        if (away is null && UseGateHandler is { } gateHandler)
        {
            TerrainPick pick = Aim();
            if (pick.Outcome == TerrainPickOutcome.Picked)
            {
                (bool handled, string? notice) = gateHandler(pick.Target);
                if (handled)
                    return notice;
            }
        }

        // 2. Boat boarding / dismount (#9879, moved from Climb to Use per #11308).
        if (away is null && !climbHeld && Carrier is IPlayerCarrier carrier && carrier.TryToggle(playerLocal, out Vector3? boardAt))
        {
            if (boardAt is Vector3 at && Teleport(at.X, at.Y, at.Z) is null)
                carrier.TryToggle(playerLocal, out _);
            return null;
        }

        // 3. Dungeon / cave entrance or exit (#11308).
        if (UseDungeonHandler is { } dungeonHandler && dungeonHandler() is string dungeonOutcome)
        {
            return dungeonOutcome;
        }

        return null;
    }

    internal void PublishNotice(string notice)
    {
        if (string.IsNullOrWhiteSpace(notice)) return;
        LastEditNotice = notice;
        EditNoticeSequence++;
    }

    /// <summary>Whether the player is in natural rock, climbed by reading the rock (#10126).</summary>
    private bool climbsNaturalRock;

    /// <summary>A diagnostic read of the natural face in front of the player, without climbing (#10126).</summary>
    internal string DescribeClimb(Vector3 forward) => climb.Describe(Session, playerLocal, forward);

    /// <summary>Diagnostics (#11226): the natural face read as climbprobe reads it, from a body centre in the session's local frame.</summary>
    internal string DescribeClimbAt(Vector3 localCentre, Vector3 forward) => climb.Describe(Session, localCentre, forward);

    /// <summary>Diagnostics (#11226): the block the controller's climb rule reads at a global cell (the Engine's own voxel).</summary>
    internal BlockId ClimbBlockAt(long x, long y, long z) => climb.BlockAt(Session, x, y, z);

    /// <summary>Diagnostics (#11226): which climb rule the controller uses here (natural rock in a separate space; blocks in the walking world).</summary>
    internal bool ClimbsNaturalRock => climbsNaturalRock;

    /// <summary>Diagnostics (#11226): whether the player holds a face, the rail last composed, the yaw they look along.</summary>
    internal (bool Held, ClimbRail? Rail, double YawRadians) ClimbState => (climbHeld, climb.LastRail, camera.Look.YawRadians);

    /// <summary>
    /// A separate space's still water (a cave's lakes and pools, #10094), set by its owner while the player is in it: for a
    /// place in the session, the water's surface and bed there, or null.
    /// </summary>
    internal Func<Vector3, (float Surface, float Bed)?>? SeparateWater { get; set; }

    /// <summary>
    /// A cave's still water in the open world's own session (a cave under the world, #10889), set by its owner while the
    /// cave is dressed: for a place in the walking session, its lake's or pool's surface and bed there, or null.
    /// </summary>
    internal Func<Vector3, (float Surface, float Bed)?>? CaveWater { get; set; }

    /// <summary>
    /// Makes the world under a saved position ready before the session continues there (#10889: a cave under the world is
    /// generated and admitted, so a session that ended in one resumes in it rather than in rock). Given world feet metres.
    /// </summary>
    internal Action<Vector3>? PrepareUnderground { get; set; }

    /// <summary>Shared <see cref="Modules.Places.WorldLocations"/> authority governing separate-space crossings and continuation spots (#13416).</summary>
    internal WorldLocations? WorldLocations { get; set; }

    /// <summary>Optional room-check override for separate-space crossings (used by regression tests to verify failed crossing rollback, #13416).</summary>
    internal Func<Traveller, Spot, IReadOnlyList<Arrival>, Spot?>? SeparateSpaceRoomOverride { get; set; }

    /// <summary>Optional refusal override for separate-space crossings (used by regression tests, #13416).</summary>
    internal Func<Trip, string?>? SeparateSpaceRefuseOverride { get; set; }

    /// <summary>
    /// Optional owner-provided exit coordinator for externally owned separate spaces (such as <see cref="Dungeons.DungeonModule"/>)
    /// so <see cref="Teleport"/> and <see cref="TeleportToGround"/> commit through <see cref="WorldLocations"/> before the space closes (#13416 R13416-2).
    /// </summary>
    internal Func<PlayerWorldPosition, Spot, (bool Handled, bool Succeeded, string? Refusal)>? ExternalSeparateSpaceTeleport { get; set; }

    /// <summary>Last crossing refusal reported by <see cref="Teleport"/> or <see cref="TeleportToGround"/>, or null when not refused by a crossing (#13416 R13416-2).</summary>
    internal string? LastTeleportRefusal { get; private set; }

    /// <summary>Whether the player is in a separate space (a dungeon) rather than the open world.</summary>
    internal bool InSeparateSpace => away is not null;

    /// <summary>Raised whenever the player enters (<c>true</c>) or leaves (<c>false</c>) a separate spatial session (#13267).</summary>
    internal event Action<bool>? SpaceChanged;

    /// <summary>
    /// Moves the player into a separate, finite space: its own spatial session, never rebased or
    /// streamed, with its origin at zero, so its local and global coordinates agree. When <see cref="WorldLocations"/>
    /// is bound, routes atomically through <see cref="Crossings"/> so <see cref="ICrossingRules.Moved"/> moves carried
    /// goods on commit and leaves state intact on refusal or <see cref="TripOutcome.NoRoom"/> (#13416).
    /// </summary>
    /// <param name="naturalRock">Whether the space's faces are natural rock (a generated cave, #10126), climbed by reading the rock rather than its blocks.</param>
    internal void EnterSeparateSpace(SpatialSession session, Vector3 standingFeet, bool naturalRock = false, string? placeName = null)
    {
        EnsureStarted();
        if (away is not null)
        {
            throw new InvalidOperationException("The player is already in a separate space.");
        }

        string apartPlace = !string.IsNullOrWhiteSpace(placeName)
            ? placeName
            : debugRoom is not null ? $"room:{debugRoom.Spec.Id}" : $"apart:{++separateSpaceSerial}";

        if (WorldLocations is WorldLocations loc)
        {
            Spot returnSpot = new(PlayerRecovery.OverworldPlace, WorldFeetPosition, YawRadians);
            Spot destination = new(apartPlace, standingFeet, YawRadians);
            TripEnd end = loc.CrossIntoApartPlace(
                why: "separate-enter",
                apartPlace: apartPlace,
                destination: destination,
                returnSpot: returnSpot,
                refuses: SeparateSpaceRefuseOverride,
                findRoom: SeparateSpaceRoomOverride,
                applyMoved: (_, arrivals) => CommitEnterSeparateSpace(session, apartPlace, arrivals[0].At.Feet, naturalRock));
            if (end.Arrived) return;
            return;
        }

        climbsNaturalRock = naturalRock;
        away = new SeparateSpace(session, playerGlobal);
        currentPlace = apartPlace;
        Place(PlayerWorldPosition.FromWorld(standingFeet.X, standingFeet.Y + (PlayerConstants.StandingHeight / 2f) + PlayerConstants.SpawnClearance, standingFeet.Z));
        SpaceChanged?.Invoke(true);
    }

    /// <summary>
    /// Commits entering a separate spatial session from inside <see cref="ICrossingRules.Moved"/> (#13416).
    /// Caller owns <see cref="Crossings"/> commit ordering and <see cref="WorldLocations.CrossingCommitted"/>.
    /// </summary>
    internal void CommitEnterSeparateSpace(SpatialSession session, string apartPlace, Vector3 standingFeet, bool naturalRock = false)
    {
        EnsureStarted();
        if (away is not null)
            throw new InvalidOperationException("The player is already in a separate space.");

        climbsNaturalRock = naturalRock;
        away = new SeparateSpace(session, playerGlobal);
        currentPlace = apartPlace;
        Place(PlayerWorldPosition.FromWorld(standingFeet.X, standingFeet.Y + (PlayerConstants.StandingHeight / 2f) + PlayerConstants.SpawnClearance, standingFeet.Z));
    }

    /// <summary>Moves the player within the separate space they are in, standing at a point.</summary>
    internal void MoveWithinSeparateSpace(Vector3 standingFeet)
    {
        EnsureStarted();
        if (away is null)
        {
            throw new InvalidOperationException("The player is not in a separate space.");
        }

        Place(PlayerWorldPosition.FromWorld(standingFeet.X, standingFeet.Y + (PlayerConstants.StandingHeight / 2f) + PlayerConstants.SpawnClearance, standingFeet.Z));
    }

    /// <summary>
    /// Commits returning to the overworld spatial session from inside <see cref="ICrossingRules.Moved"/> (#13416),
    /// keeping any separate spatial session alive until <see cref="IGetsReady.Arrived"/> disposes it after carried goods move.
    /// </summary>
    internal void CommitReturnFromSeparateSpace(in Spot landedOverworldSpot)
    {
        EnsureStarted();
        SeparateSpace? previous = away;
        away = null;
        climbsNaturalRock = false;
        currentPlace = PlayerRecovery.OverworldPlace;
        if (previous is SeparateSpace space)
        {
            Vector3 savedFeet = new(
                (float)space.Return.WorldX,
                (float)(space.Return.WorldY - (PlayerBody.Height(CharacterStance.Standing) / 2f)),
                (float)space.Return.WorldZ);
            if (Vector3.DistanceSquared(landedOverworldSpot.Feet, savedFeet) < 0.05f)
            {
                Place(space.Return);
                return;
            }
        }

        Place(StandingAt(landedOverworldSpot.Feet.X, landedOverworldSpot.Feet.Y, landedOverworldSpot.Feet.Z));
    }

    /// <summary>
    /// Commits a teleport exit from a separate spatial session to a validated overworld destination from inside
    /// <see cref="ICrossingRules.Moved"/> (#13416 R13416-2), keeping the old session alive until
    /// <see cref="IGetsReady.Arrived"/> closes it after carried goods transfer.
    /// </summary>
    internal void CommitTeleportReturnFromSeparateSpace(PlayerWorldPosition requestedPlace, in Spot landedOverworldSpot, in Spot requestedSpot)
    {
        EnsureStarted();
        away = null;
        climbsNaturalRock = false;
        currentPlace = PlayerRecovery.OverworldPlace;
        if (Vector3.DistanceSquared(landedOverworldSpot.Feet, requestedSpot.Feet) < 1e-4f)
        {
            Place(requestedPlace);
            return;
        }

        Place(StandingAt(landedOverworldSpot.Feet.X, landedOverworldSpot.Feet.Y, landedOverworldSpot.Feet.Z));
    }

    /// <summary>Disposes any closed debug room / landscape study session after <see cref="ICrossingRules.Moved"/> has transferred carried goods (#13416).</summary>
    internal void FinalizeSeparateSpaceReturn(bool wasDebugRoom)
    {
        if (wasDebugRoom)
        {
            if (debugRoom is DebugRoomSession closing)
            {
                DebugRoomClosing?.Invoke(closing.Session);
            }
            debugRoom?.Dispose();
            debugRoom = null;
            terrain.DrawOpenWorld(true);
            DebugRoomChanged?.Invoke(null);
        }
        landscapeSpace?.Dispose();
        landscapeSpace = null;
        landscapeEntered = false;
    }

    /// <summary>Brings the player back to where they left the open world. A player already there stays put.</summary>
    internal void ReturnFromSeparateSpace()
    {
        EnsureStarted();
        bool wasDebugRoom = debugRoom is not null;
        bool wasAway = away is not null;

        if (WorldLocations is WorldLocations loc && (wasAway || loc.IsPlayerInApartPlace))
        {
            TripEnd end = loc.CrossOutOfApartPlace(
                why: "separate-return",
                refuses: SeparateSpaceRefuseOverride,
                findRoom: SeparateSpaceRoomOverride,
                applyMoved: (_, arrivals) => CommitReturnFromSeparateSpace(arrivals[0].At),
                onArrived: () => FinalizeSeparateSpaceReturn(wasDebugRoom));
            if (end.Arrived) return;
            return;
        }

        if (away is SeparateSpace space)
        {
            away = null;
            climbsNaturalRock = false;
            currentPlace = PlayerRecovery.OverworldPlace;
            Place(space.Return);
        }
        if (wasAway)
            SpaceChanged?.Invoke(false);
        FinalizeSeparateSpaceReturn(wasDebugRoom);
    }

    /// <summary>Warps the player immediately into an artificial debug room (#11275, #11289), atomically via <see cref="Crossings"/> when <see cref="WorldLocations"/> is bound (#13416).</summary>
    internal bool EnterDebugRoom(DebugRoomSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        EnsureStarted();
        if (InSeparateSpace)
        {
            ReturnFromSeparateSpace();
            if (InSeparateSpace) return false;
        }

        DebugRoomSession session = new(engine, terrain, spec);
        string apartPlace = $"room:{spec.Id}";

        if (WorldLocations is WorldLocations loc)
        {
            Spot returnSpot = new(PlayerRecovery.OverworldPlace, WorldFeetPosition, YawRadians);
            Spot destination = new(apartPlace, session.SpawnFeet, (float)session.SpawnYawRadians);
            TripEnd end = loc.CrossIntoApartPlace(
                why: "debug-room",
                apartPlace: apartPlace,
                destination: destination,
                returnSpot: returnSpot,
                refuses: SeparateSpaceRefuseOverride,
                findRoom: SeparateSpaceRoomOverride,
                applyMoved: (_, arrivals) =>
                {
                    debugRoom = session;
                    terrain.DrawOpenWorld(false);
                    CommitEnterSeparateSpace(session.Session, apartPlace, arrivals[0].At.Feet, naturalRock: false);
                    camera.Place(new LookState(session.SpawnYawRadians, session.SpawnPitchRadians));
                    bodyMotion.Cut();
                },
                onArrived: () =>
                {
                    PublishCamera();
                    ui.PublishPlayer(ToUiFacts());
                    PublishRuntimeComponent();
                    DebugRoomChanged?.Invoke(session);
                },
                onFailed: () => session.Dispose());
            return end.Arrived;
        }

        debugRoom = session;
        terrain.DrawOpenWorld(false);
        EnterSeparateSpace(session.Session, session.SpawnFeet, naturalRock: false, placeName: apartPlace);
        camera.Place(new LookState(session.SpawnYawRadians, session.SpawnPitchRadians));
        bodyMotion.Cut();
        PublishCamera();
        ui.PublishPlayer(ToUiFacts());
        PublishRuntimeComponent();
        DebugRoomChanged?.Invoke(session);
        return true;
    }

    /// <summary>Rebuilds the active debug room cleanly (restoring dug blocks and spawn pose).</summary>
    internal bool ResetDebugRoom()
    {
        if (debugRoom is not DebugRoomSession current) return false;
        DebugRoomSpec spec = current.Spec;
        return EnterDebugRoom(spec);
    }

    /// <summary>Diagnostic readout for the currently active debug room.</summary>
    internal string DebugRoomReadout() =>
        debugRoom is DebugRoomSession room
            ? room.Readout(WorldFeetPosition, motion.ControlledVelocity, Footing, DigStrength, lastTerrainEdit)
            : "room=none";

    /// <summary>What was restored at start and how the continuation save is going.</summary>
    internal string ContinuationReadout() => string.Create(CultureInfo.InvariantCulture,
        $"{continuation.Readout()} feet={WorldFeetPosition.X:F2},{WorldFeetPosition.Y:F2},{WorldFeetPosition.Z:F2} health={Vitals.State.Health} experience={Progress.Experience} level={Progress.Level}");

    /// <summary>Returns one bounded product-owned explanation of the latest movement update.</summary>
    internal string DebugReadout()
    {
        EnsureStarted();
        string stepReadout = lastStepReceipt is not CharacterStepReceipt receipt
            ? "none"
            : string.Create(CultureInfo.InvariantCulture,
                $"attempted={receipt.Step.Attempted};accepted={receipt.Step.Accepted};wish={PlayerInputDiagnostics.Format(receipt.WishVelocity)};displacement={PlayerInputDiagnostics.Format(receipt.Displacement)};blocked={receipt.BlockFlags};casts={receipt.CastCount}");
        return string.Create(CultureInfo.InvariantCulture,
            $"updates={updateCount};simulationStep={lastSimulationStep};admittedSteps={lastAdmittedStepCount};controllerSteps={lastControllerStepCount};{diagnostics.Readout()};")
            + string.Create(CultureInfo.InvariantCulture,
            $"intent={PlayerInputDiagnostics.Format(input.LastFrame.PlanarIntent)};lookDelta={PlayerInputDiagnostics.Format(input.LastFrame.LookDelta)};jump={input.LastFrame.JumpHeld};crouch={onFoot.WantsCrouch};sprint={onFoot.SprintOn};standWaits={onFoot.StandWaits};steps={onFoot.TotalSteps};")
            + string.Create(CultureInfo.InvariantCulture,
            $"before={PlayerInputDiagnostics.Format(lastUpdatePositionBefore)};after={PlayerInputDiagnostics.Format(lastUpdatePositionAfter)};yaw={Angles.ToDegrees(camera.Look.YawRadians):F2};pitch={Angles.ToDegrees(camera.Look.PitchRadians):F2};grounded={motion.Grounded};stance={motion.Stance};")
            + $"{camera.Readout()};cameraPosition={PlayerInputDiagnostics.Format(EyePosition())};step=[{stepReadout}];lastMovement=[{diagnostics.MovementReadout()}];water=[{water.LastCheck}];footing={Footing};speed={new Vector2(motion.ControlledVelocity.X, motion.ControlledVelocity.Z).Length():F2};climb=[{climb.LastRail?.ToString() ?? "none"}];climbHeld={climbHeld};swim=[state={lastSwimStep.State} current={inWater.LastCurrent.X:F2},{inWater.LastCurrent.Z:F2} exposure={inWater.CurrentExposure:F2}s share={lastSwimStep.CurrentShare:F2} push={lastSwimStep.CurrentApplied.X:F2},{lastSwimStep.CurrentApplied.Z:F2} airwaysSubmerged={lastSwimStep.AirwaysSubmerged}];aboard={aboard};seated={Carrier?.Seated == true};platform=[{(lastStepReceipt is CharacterStepReceipt last ? string.Create(CultureInfo.InvariantCulture, $"{last.Platform.Present}:{last.Platform.Entity}:{PlayerInputDiagnostics.Format(last.Platform.CarriedDisplacement)}") : "none")}];stamina={Stamina.Current.ToString("F1", CultureInfo.InvariantCulture)}/{Stamina.Maximum};hazards=[{Hazards.Readout()}];recoveries={recoveries};lastRecovery=[{lastRecovery}];landscape=[{landscapeSpace?.Readout ?? "overworld"}];debugRoom=[{debugRoom?.Spec.Id ?? "none"}];digStrength={DigStrength:0.#};bounds=[{(Bound is null ? "none" : string.Create(CultureInfo.InvariantCulture, $"turnBacks={TurnBacks};last={TurnedBack?.Side.ToString() ?? "none"}@{TurnedBack?.Step ?? -1}"))}]";
    }

    /// <summary>Returns the latest product interaction outcome without retaining Engine gameplay state.</summary>
    internal string TerrainEditReadout()
    {
        EnsureStarted();
        return TerrainWorldEditResult.Format(lastTerrainEdit);
    }

    /// <summary>
    /// Non-moving placement check matching <see cref="Teleport"/>: returns whether a standing body fits either at
    /// the asked world position or standing on that column's ground, without moving the player (#13196 R13196-2).
    /// </summary>
    internal bool CanTeleport(double x, double y, double z)
    {
        EnsureStarted();
        PlayerWorldPosition asked = PlayerWorldPosition.FromWorld(x, y, z);
        PlayerWorldPosition onGround = StandingAt(x, terrain.GroundAt(x, z), z);
        return Fits(asked) || Fits(onGround);
    }

    /// <summary>
    /// Moves the live player through the ordinary product state and Engine publication lane. The
    /// player goes where asked if a standing body fits there, else onto the ground of that column
    /// if it fits there; a body placed inside the world would stop the character controller, so
    /// otherwise nothing moves and the answer is null. Exiting any separate space (including a
    /// dungeon) routes atomically through <see cref="WorldLocations"/> so carried goods transfer
    /// before closure and any failure leaves the current session intact (#13416 R13416-2).
    /// </summary>
    internal PlayerRuntimeComponent? Teleport(double x, double y, double z)
    {
        EnsureStarted();
        LastTeleportRefusal = null;
        PlayerWorldPosition asked = PlayerWorldPosition.FromWorld(x, y, z);
        double groundY = terrain.GroundAt(x, z);
        PlayerWorldPosition onGround = StandingAt(x, groundY, z);
        PlayerWorldPosition place;
        Spot targetSpot;
        if (Fits(asked))
        {
            place = asked;
            float halfHeight = PlayerBody.Height(CharacterStance.Standing) / 2f;
            targetSpot = new Spot(PlayerRecovery.OverworldPlace, new Vector3((float)asked.WorldX, (float)(asked.WorldY - halfHeight), (float)asked.WorldZ), YawRadians);
        }
        else if (Fits(onGround))
        {
            place = onGround;
            targetSpot = new Spot(PlayerRecovery.OverworldPlace, new Vector3((float)x, (float)groundY, (float)z), YawRadians);
        }
        else
        {
            return null;
        }

        return TeleportValidated(place, targetSpot);
    }

    /// <summary>
    /// Whether the ground about a point can be read now (#11390); if not, it starts being made ready on workers.
    /// </summary>
    internal bool ArrivalReady(double x, double z) => terrain.ArrivalReady(x, z);

    /// <summary>
    /// Runs an arrival at a point now if its ground is ready (true), else once it is (false), from a later update (#11390): the
    /// player stays where they stand meanwhile and the world goes on. A later arrival replaces one still waiting.
    /// </summary>
    internal bool ArriveWhenReady(double x, double z, Action arrive)
    {
        ArgumentNullException.ThrowIfNull(arrive);
        if (terrain.ArrivalReady(x, z))
        {
            pendingArrival = null;
            arrive();
            return true;
        }

        pendingArrival = (x, z, arrive);
        return false;
    }

    /// <summary>Where an arrival waits for its ground to be made ready, or null (readouts).</summary>
    internal (double X, double Z)? PendingArrival => pendingArrival is { } pending ? (pending.X, pending.Z) : null;

    /// <summary>What a pending arrival's ground still waits for (#11489); empty when none waits.</summary>
    internal string ArrivalWaiting => pendingArrival is null ? "" : terrain.ArrivalWaiting;

    private (double X, double Z, Action Arrive)? pendingArrival;

    /// <summary>Makes a waiting arrival once its ground is ready: each walking update, and each update on the map.</summary>
    internal void ArriveIfReady()
    {
        if (pendingArrival is not { } pending) return;
        long asked = System.Diagnostics.Stopwatch.GetTimestamp();
        bool ready = terrain.ArrivalReady(pending.X, pending.Z);
        long checkedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!ready) return;
        pendingArrival = null;
        pending.Arrive();
        // Where the arriving update's time went: the last readiness check, then the move with the terrain's sync about it.
        LastArrivalTiming = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"check={System.Diagnostics.Stopwatch.GetElapsedTime(asked, checkedAt).TotalMilliseconds:F1} arrive={System.Diagnostics.Stopwatch.GetElapsedTime(checkedAt).TotalMilliseconds:F1} [{terrain.SyncTiming}]");
    }

    /// <summary>How long the last waited arrival's update spent checking and moving the player (#11390); empty before one.</summary>
    internal string LastArrivalTiming { get; private set; } = "";

    /// <summary>Moves the live player onto the ground of a column, if a standing body fits there (#11266, a grid reference's cell).</summary>
    internal PlayerRuntimeComponent? TeleportToGround(double x, double z)
    {
        EnsureStarted();
        LastTeleportRefusal = null;
        double groundY = terrain.GroundAt(x, z);
        PlayerWorldPosition onGround = StandingAt(x, groundY, z);
        if (!Fits(onGround)) return null;
        Spot targetSpot = new(PlayerRecovery.OverworldPlace, new Vector3((float)x, (float)groundY, (float)z), YawRadians);
        return TeleportValidated(onGround, targetSpot);
    }

    private PlayerRuntimeComponent? TeleportValidated(PlayerWorldPosition place, Spot targetSpot)
    {
        bool inApart = away is not null || landscapeSpace is not null || debugRoom is not null || WorldLocations?.IsPlayerInApartPlace == true;
        if (!inApart)
        {
            away = null;
            currentPlace = PlayerRecovery.OverworldPlace;
            Place(place);
            return entityWorld.Get(playerEntity, RuntimeComponent);
        }

        if (landscapeSpace is null && debugRoom is null && ExternalSeparateSpaceTeleport is { } exitExternal)
        {
            (bool handled, bool succeeded, string? refusal) = exitExternal(place, targetSpot);
            if (handled)
            {
                if (!succeeded)
                {
                    LastTeleportRefusal = refusal;
                    return null;
                }

                return entityWorld.Get(playerEntity, RuntimeComponent);
            }
        }

        bool wasDebugRoom = debugRoom is not null;
        if (WorldLocations is WorldLocations loc)
        {
            TripEnd end = loc.CrossOutOfApartPlace(
                why: "separate-teleport",
                explicitTarget: targetSpot,
                refuses: SeparateSpaceRefuseOverride,
                findRoom: SeparateSpaceRoomOverride,
                applyMoved: (_, arrivals) => CommitTeleportReturnFromSeparateSpace(place, arrivals[0].At, targetSpot),
                onArrived: () => FinalizeSeparateSpaceReturn(wasDebugRoom));
            if (!end.Arrived)
            {
                LastTeleportRefusal = end.Why ?? end.How.ToString();
                return null;
            }

            return entityWorld.Get(playerEntity, RuntimeComponent);
        }

        bool wasAway = away is not null;
        away = null;
        climbsNaturalRock = false;
        currentPlace = PlayerRecovery.OverworldPlace;
        Place(place);
        if (wasAway)
            SpaceChanged?.Invoke(false);
        FinalizeSeparateSpaceReturn(wasDebugRoom);
        return entityWorld.Get(playerEntity, RuntimeComponent);
    }

    /// <summary>
    /// Moves the live player exactly where asked if a standing body fits there, and nowhere otherwise (no fall back to the
    /// column's ground): for walks through caves under the world (#10889), whose ground far above is not where they are.
    /// </summary>
    internal PlayerRuntimeComponent? TeleportExact(double x, double y, double z)
    {
        EnsureStarted();
        if (away is not null) return null;
        PlayerWorldPosition asked = PlayerWorldPosition.FromWorld(x, y, z);
        if (!Fits(asked))
        {
            return null;
        }

        Place(asked);
        return entityWorld.Get(playerEntity, RuntimeComponent);
    }

    /// <summary>When <see langword="true"/>, <see cref="World.ExpeditionAutosave"/> schedules periodic and teardown continuation saves.</summary>
    internal bool AutosaveManaged { get; set; }

    /// <summary>
    /// Saves the continuation now rather than at its next due step: map travel settles the
    /// party's position through it whenever the journey stops.
    /// </summary>
    internal bool SaveContinuationNow()
    {
        EnsureStarted();
        return continuation.Save(Continuation(), CurrentStep);
    }

    /// <summary>Visits an authored terrain study through the ordinary relocation path.</summary>
    internal bool VisitLandscape(string name)
    {
        if (InSeparateSpace && landscapeSpace is null && debugRoom is null) return false;
        const string FullSuffix = "full";
        bool full = name.EndsWith(FullSuffix, StringComparison.Ordinal);
        string id = full ? name[..^FullSuffix.Length] : name;
        if (Modules.WorldGen.LandscapeStudies.Find(id) is not { } study) return false;
        if (landscapeSpace is not null || debugRoom is not null) ReturnFromSeparateSpace();
        landscapeSpace = terrain.CreateLandscapeStudy(study);
        return true;
    }

    internal void ActivateCamera()
    {
        camera.Activate();
        bodyMotion.Cut();
    }

    internal float YawRadians => camera.Look.YawRadians;

    /// <summary>
    /// Keeps the ground streaming in around where the player stands while another view owns the camera
    /// and the player is not updated, as during a town visit (#9895).
    /// </summary>
    internal void HoldResidency()
    {
        if (started && away is null) terrain.SynchronizeAround(playerGlobal.FloorVoxel());
    }

    internal void ClearInput()
    {
        input.Reset();
        jumpPending = false;
        impulsePending = false;
        jumpHeld = false;
        impulseHeld = false;
        letGoPending = false;
        onFoot.ReleaseInput();
        seizedSprintSwitched = false;
        lastMoveStep = default;
        OnInputCleared?.Invoke();
    }

    /// <summary>
    /// Drops held gameplay keys/buttons, toggles, sprint/crouch/jump holds, and buffered presses across a
    /// focus handoff (such as screen or map open/close) without resetting <see cref="StickControl"/> or
    /// physical controller stick axes, preserving independent per-stick post-deadzone latches (#13264).
    /// </summary>
    internal void ClearHoldsForFocusHandoff()
    {
        input.ClearGameplayHoldsPreservingLookAxes();
        jumpPending = false;
        impulsePending = false;
        jumpHeld = false;
        impulseHeld = false;
        letGoPending = false;
        onFoot.ReleaseInput();
        seizedSprintSwitched = false;
        lastMoveStep = default;
        OnInputCleared?.Invoke();
    }

    /// <summary>Stands the player at a place in the session they are now in, at rest.</summary>
    private void Place(PlayerWorldPosition place)
    {
        playerGlobal = place;
        WorldOriginReadout origin = engine.WorldOrigin.Read(new WorldOriginReadRequest(Session));
        playerLocal = playerGlobal.ToLocal(origin);
        motion = PlayerBody.AtRest(playerLocal);
        onFoot.Place(CharacterStance.Standing);
        inWater.Place();
        lastSwimStep = default;
        seizedSprintSwitched = false;
        recovery.Invalidate();
        lastMoveStep = default;
        lastRecoveryResult = null;
        footstepFeedback.Appear(PlayerRecovery.ToFeet(playerLocal, PlayerBody.Height(motion.Stance)), camera.Look.YawRadians);
        climbHeld = false;
        headSubmerged = false;
        headInNativeOcean = false;
        controllerStepAccumulator = 0d;
        jumpPending = false;
        impulsePending = false;
        pendingCombatImpulse = Vector3.Zero;
        pendingMoveShove = Vector3.Zero;
        takeHoldSeconds = 0d;
        letGoPending = false;
        closedBoxCount = 0;
        closedBoxWriteCursor = 0;
        lastObservedPiecesRevision = Pieces?.Set.Revision ?? -1L;
        if (away is null)
        {
            terrain.SynchronizeAround(playerGlobal.FloorVoxel());
        }

        camera.Cut();
        bodyMotion.Cut();
        PublishCamera();
        ui.PublishPlayer(ToUiFacts());
        PublishRuntimeComponent();
    }

    /// <summary>Whether the player's body covers a cell, so an edit that would fill it can be refused.</summary>
    internal bool Occupies(TerrainVoxelAddress voxel) => OverlapsVoxel(voxel);

    /// <summary>A fresh session: the player returns to where they started with full vitals and no progress.</summary>
    internal void Restart()
    {
        EnsureStarted();
        Vitals.Reset();
        Progress.Reset();
        Stamina.Refill(Sheet.Derived.MaximumStamina);
        Hazards.Clear(Stamina);
        footstepFeedback.Appear(PlayerRecovery.ToFeet(playerLocal, PlayerBody.Height(motion.Stance)), camera.Look.YawRadians);
        hitsHeard = Vitals.HitsTaken;
        // Clear pre-restart edit notice before MoveHome() publishes so Restart never replays a stale refusal (#11785 R11785-15).
        LastEditNotice = string.Empty;
        EditNoticeSequence = 0;
        camera.Place(StartingLook, resetAim: true);
        bodyMotion.Cut();
        MoveHome();
    }

    public void Dispose()
    {
        if (started && !AutosaveManaged)
        {
            continuation.Save(Continuation(), CurrentStep);
        }

        terrain.Edited -= OnTerrainEdited;
        debugRoom?.Dispose();
        debugRoom = null;
        landscapeSpace?.Dispose();
        landscapeSpace = null;
        camera.Dispose();
        if (ownsInput) input.Dispose();
        else input.Reset();
        started = false;
        entityWorld.Dispose();
    }

    /// <summary>Feeds crouch and sprint hold-vs-switch controls into shared <see cref="OnFoot"/> and seized-struggle state (#13193).</summary>
    private void SyncOnFootInput(ReadOnlySpan<ProductInputEvent> rawEvents)
    {
        for (int i = 0; i < rawEvents.Length; i++)
        {
            if (rawEvents[i].Kind == InputEventKind.Clear)
            {
                onFoot.ReleaseInput();
                seizedSprintSwitched = false;
                break;
            }
        }

        bool seized = Hazards.SeizedBy is not null;
        if (!seized)
        {
            seizedSprintSwitched = false;
        }

        bool crouchSwitched = input.Controls.IsSwitched(WanderingControls.Crouch);
        if (crouchSwitched)
        {
            foreach (Rusty.Engine.Input.ActionEvent ev in input.Happened)
            {
                if (ev.Action == WanderingControls.Crouch && ev.Edge == Rusty.Engine.Input.ActionEdge.Pressed)
                {
                    onFoot.ToggleCrouch();
                    if (seized && onFoot.WantsCrouch && !PlayerMovement.Tuning.CanSprintCrouched)
                    {
                        seizedSprintSwitched = false;
                    }
                }
            }
        }
        else
        {
            bool crouchHeld = input.Controls.Held(WanderingControls.Crouch);
            onFoot.Crouch(crouchHeld, fromHold: true);
            if (seized && input.Controls.Pressed(WanderingControls.Crouch) && !PlayerMovement.Tuning.CanSprintCrouched)
            {
                seizedSprintSwitched = false;
            }
        }

        bool sprintSwitched = input.Controls.IsSwitched(WanderingControls.Sprint);
        if (sprintSwitched)
        {
            if (!lastSprintSwitched)
            {
                onFoot.Sprint(false);
                seizedSprintSwitched = false;
            }

            foreach (Rusty.Engine.Input.ActionEvent ev in input.Happened)
            {
                if (ev.Action == WanderingControls.Sprint && ev.Edge == Rusty.Engine.Input.ActionEdge.Pressed)
                {
                    if (seized)
                    {
                        seizedSprintSwitched = !seizedSprintSwitched;
                    }
                    else
                    {
                        onFoot.ToggleSprint();
                    }
                }
            }
        }
        else
        {
            seizedSprintSwitched = false;
            onFoot.Sprint(input.Controls.Held(WanderingControls.Sprint));
        }

        lastSprintSwitched = sprintSwitched;
    }

    /// <summary>
    /// Runs the character controller for every fixed step the Engine admitted this update. The
    /// controller steps at its own rate, so the accumulator carries any remainder.
    /// </summary>
    private void StepCharacter(PlayerInputFrame frame, Vector3 lookForward, Vector3 lookRight, double elapsedSeconds)
    {
        controllerStepAccumulator += elapsedSeconds;
        lastControllerStepCount = 0U;
        lastStepReceipt = null;
        int plannedSteps = (int)Math.Floor((controllerStepAccumulator + PlayerConstants.ControllerStepEpsilon) / PlayerConstants.ControllerStepSeconds);
        Vector3 shovePerStep = plannedSteps > 0 && pendingMoveShove != Vector3.Zero
            ? pendingMoveShove / plannedSteps
            : Vector3.Zero;
        if (plannedSteps > 0)
        {
            pendingMoveShove = Vector3.Zero;
        }

        bool consumedUpdateImpulse = false;
        while (controllerStepAccumulator + PlayerConstants.ControllerStepEpsilon >= PlayerConstants.ControllerStepSeconds)
        {
            float stepSeconds = (float)PlayerConstants.ControllerStepSeconds;
            commandSequence = checked(commandSequence + 1UL);

            // A boat moves first, by this step's paddle, and stands in the step as a collider that carries whoever is on it (#9879).
            IPlayerCarrier? carrier = away is null ? Carrier : null;
            bool seated = carrier?.Seated == true;
            CharacterObstacle? ride = carrier?.Step(stepSeconds, seated ? frame.PlanarIntent : Vector2.Zero, playerLocal, aboard);
            CharacterSupport support = ride is CharacterObstacle on && aboard
                ? new CharacterSupport(true, CharacterSupportLifecycle.Active, on.Entity, on.Transform)
                : default;
            PlayerInputFrame body = seated ? frame with { PlanarIntent = Vector2.Zero } : frame;
            ReadOnlyMemory<CharacterObstacle> obstacles = Obstacles(ride);

            ClimbGrip climbGrip = climbHeld
                ? letGoPending || Stamina.Exhausted ? ClimbGrip.None : ClimbGrip.Holding
                : takeHoldSeconds > 0d && Stamina.CanTakeHold ? ClimbGrip.Taking : ClimbGrip.None;
            bool collidersPending = CollidersPending;
            float bodyHeight = PlayerBody.Height(motion.Stance);
            BodySize bodySize = new(controllerConfig.Shape.Radius, bodyHeight);
            Vector3 localFeet = playerLocal - (Vector3.UnitY * (bodyHeight * 0.5f));
            SwimPlan swimPlan = default;
            if (!collidersPending)
            {
                // Standing in a boat is not swimming (#9902): its hull carries them even when waves dip feet below rest level.
                WaterFact waterFact = aboard
                    ? WaterFact.Dry
                    : WaterFactOverride?.Invoke(localFeet) is WaterFact customWater
                        ? customWater
                        : SampleLiveWater(wasSwimming: inWater.Swimming, leavesWater: false);
                if (waterFact.Present && !waterFact.OnIce && !waterFact.UnderBed
                    && waterFact.Depth > PlayerSwimming.WadeDepth
                    && LeavesWater(body, lookForward, climbGrip))
                {
                    waterFact = waterFact with { LeavesWater = true };
                }

                float verticalIntent = (body.JumpHeld ? 1f : 0f) - (onFoot.WantsCrouch ? 1f : 0f);
                swimPlan = inWater.Prepare(waterFact, localFeet, bodySize, verticalIntent, stepSeconds, motion);
            }

            bool swimming = !collidersPending && swimPlan.Swimming;
            Vector3? seizedDraw = !swimming ? Hazards.Draw(WorldPosition) : null;
            CharacterMovementRequest climbMovement = default;
            bool climbing = !swimming && seizedDraw is null && !jumpPending
                && (climbsNaturalRock
                    ? climb.TryClimbNatural(Session, playerLocal, motion.Stance, lookForward, body.PlanarIntent.Y, climbGrip, out climbMovement)
                    : climb.TryClimb(Session, playerGlobal, playerLocal, motion.Stance, lookForward, body.PlanarIntent.Y, climbGrip, out climbMovement));
            bool aside = swimming || climbing || seated || seizedDraw is not null;

            // Surface footing (#11275): read under the feet when grounded on land/ice/wet rock, never while stepping aside, climbing, swimming, or aboard.
            Footing = motion.Grounded && !aside && !climbHeld && !swimPlan.Swimming && !aboard
                ? ResolveFooting()
                : FootingSample.Normal;
            SurfaceGrip surfaceGrip = PlayerMovement.GripFor(Footing);

            // End switched sprint if stamina cannot sustain running or the player is seized, so it never auto-resumes.
            if (!Stamina.CanSprint || Hazards.SeizedBy is not null)
            {
                onFoot.DropSprint();
            }

            if (Hazards.SeizedBy is null
                || !Stamina.CanSprint
                || (seizedSprintSwitched && frame.PlanarIntent == Vector2.Zero && !input.Controls.Pressed(WanderingControls.Sprint)))
            {
                seizedSprintSwitched = false;
            }

            Vector3 impulse = Vector3.Zero;
            if (!consumedUpdateImpulse)
            {
                impulse = (impulsePending
                    ? (lookRight * PlayerConstants.ImpulseSpeed) + (Vector3.UnitY * PlayerConstants.ImpulseLift)
                    : Vector3.Zero) + pendingCombatImpulse;
                consumedUpdateImpulse = true;
            }

            CharacterMotion before = collidersPending ? motion : swimPlan.Motion;
            MovePlan plan = onFoot.Prepare(
                controllerConfig,
                before,
                body.PlanarIntent,
                surfaceGrip,
                stepSeconds,
                shove: aside ? Vector3.Zero : shovePerStep,
                impulse: impulse,
                aside: aside);

            CharacterControllerCommand command = BuildCommand(
                body, plan, swimming, swimPlan, seizedDraw, climbing, climbMovement, stepSeconds, commandSequence);

            CharacterStepReceipt receipt;
            try
            {
                receipt = engine.Spatial.ProposeCharacterStep(new CharacterStepRequest(
                    Session,
                    playerLocal,
                    before,
                    support,
                    obstacles,
                    ReadOnlyMemory<CharacterMeshInstance>.Empty,
                    plan.Config,
                    command));
            }
            catch (EngineCallException refusal) when (PlayerRecovery.IsPenetration(refusal))
            {
                // Too deep in collision to step: shared BodyRecovery decides bounded recovery without stopping the game.
                Recover(refusal, obstacles, before, (float)elapsedSeconds);
                controllerStepAccumulator = 0d;
                break;
            }

            MoveStep moveStep = onFoot.Settle(plan, before, receipt, stepSeconds);
            lastMoveStep = moveStep;
            ActionCalm calm = ReadActionCalm?.Invoke() ?? new ActionCalm(
                Aiming: camera.Aiming,
                Crouched: moveStep.Stance == CharacterStance.Crouched);
            bodyMotion.Step(in moveStep, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, stepSeconds, in calm);
            if (!collidersPending)
            {
                lastSwimStep = inWater.Settle(swimPlan, receipt, moveStep.Body);
            }
            lastRecoveryResult = null;
            lastControllerStepCount = checked(lastControllerStepCount + 1U);
            lastStepReceipt = receipt;
            aboard = ride is CharacterObstacle stood
                && ((receipt.Platform.Present && receipt.Platform.Entity == stood.Entity) || (receipt.Ground.Present && receipt.Ground.SourceEntity == stood.Entity));
            Hear(receipt, moveStep);
            climbHeld = receipt.Movement.ClimbAttached;
            immersion = receipt.Movement.Immersion;
            jumpPending = false;
            impulsePending = false;
            pendingCombatImpulse = Vector3.Zero;
            letGoPending = false;
            takeHoldSeconds = climbHeld ? 0d : Math.Max(0d, takeHoldSeconds - PlayerConstants.ControllerStepSeconds);
            playerLocal = receipt.Transform.Translation;
            motion = moveStep.Motion;
            if (!collidersPending)
            {
                bool oceanEyeUnder = away is null && !aboard && terrain.Ocean.IsEyeUnderwater(EyePosition());
                bool airwayEyeUnder = lastSwimStep.AirwaysSubmerged
                    && !float.IsNaN(lastSwimStep.WaterSurfaceY)
                    && EyePosition().Y < lastSwimStep.WaterSurfaceY;
                headSubmerged = receipt.Movement.HeadSubmerged || oceanEyeUnder || airwayEyeUnder;
                headInNativeOcean = headSubmerged && away is null && terrain.Ocean.IsShown
                    && (oceanEyeUnder || water.LastOceanShare >= Water.WorldOcean.NativeUnderwaterMinShare);
            }
            Stamina.Tick(
                climbHeld ? PlayerStamina.OnFace(frame.PlanarIntent.Y) : motion.Grounded || motion.Wedged ? PlayerExertion.Resting : PlayerExertion.Airborne,
                PlayerConstants.ControllerStepSeconds, climbsNaturalRock && climb.LastFace is ClimbFace held ? held.Grip : 1f);
            bool struggleSprint = (onFoot.SprintOn || seizedSprintSwitched) && frame.PlanarIntent != Vector2.Zero;
            Hazards.Step(
                PlayerConstants.ControllerStepSeconds,
                struggleSprint,
                lastSwimStep.FeetWet,
                Stamina);
            if (Hazards.SeizedBy is null || !Stamina.CanSprint)
            {
                seizedSprintSwitched = false;
            }
            WorldOriginReadout origin = engine.WorldOrigin.Read(new WorldOriginReadRequest(Session));
            playerGlobal = PlayerWorldPosition.FromLocal(origin, playerLocal);

            // Healthy step tracking in place coordinates: zero allocations and zero Engine queries.
            bool collidersReady = !collidersPending;
            Spot healthySpot = new(currentPlace, WorldFeetPosition, camera.Look.YawRadians);
            BodySize healthyBody = new(controllerConfig.Shape.Radius, PlayerBody.Height(motion.Stance));
            recovery.NoteHealthy(in healthySpot, healthyBody, motion.Stance, motion.Grounded, collidersReady);
            if (Pieces is { } livePieces)
                lastObservedPiecesRevision = livePieces.Set.Revision;
            if (closedBoxCount > 0 && motion.Grounded && !PlayerOverlapsAnyClosedBox())
            {
                closedBoxCount = 0;
                closedBoxWriteCursor = 0;
            }

            controllerStepAccumulator -= PlayerConstants.ControllerStepSeconds;
        }

        input.SyncSwitchedSprint(onFoot.SprintSwitched || seizedSprintSwitched);
    }

    /// <summary>Raises surface-aware footfalls and body cues through <see cref="PlayerFootstepFeedback"/> (<see cref="WalkerFootsteps"/> + <see cref="Footsteps"/>) while preserving deliberate movement gating (#13421).</summary>
    private void Hear(CharacterStepReceipt receipt, MoveStep moveStep)
    {
        BodyStep bodyStep = new(
            motion.Grounded,
            receipt.Motion.Grounded,
            -motion.ControlledVelocity.Y,
            receipt.Motion.ControlledVelocity.Y,
            moveStep.Travelled,
            immersion,
            receipt.Movement.Immersion,
            climbHeld,
            receipt.Movement.ClimbAttached,
            motion.Wedged,
            DeliberateSteps: moveStep.StepsEarned);
        BodySound heard = footstepFeedback.HearStep(
            in bodyStep,
            in moveStep,
            camera.Look.YawRadians,
            (float)PlayerConstants.ControllerStepSeconds,
            aboard,
            crouched: moveStep.Stance == CharacterStance.Crouched,
            encumbrance: 0f,
            cues,
            out _);
        heardSinceTaken |= heard;
    }

    private SurfaceTag ClassifyPlayerFootstepSurface(Vector3 localAt, FootstepKind _)
    {
        Vector3 world = away is null ? frame.ToWorld(localAt) : localAt;
        bool inWaterNow = immersion >= PlayerFootfalls.SplashImmersion || lastSwimStep.FeetWet;
        bool snowy = false;
        BlockId block;

        if (debugRoom is not null)
        {
            block = BlockId.Stone;
        }
        else if (away is null)
        {
            Water.WaterSample sample = water.LastSample ?? terrain.Water.Sample(world.X, world.Z);
            if (sample.Wet && !sample.Ice && world.Y <= sample.Top + 0.2d)
                inWaterNow = true;

            (long ux, long uy, long uz) = PlayerFooting.UnderfootCell(world);
            block = (BlockId)terrain.MaterialAt(new TerrainVoxelAddress(ux, uy, uz));
            if (block == BlockId.Air)
                block = terrain.SurfaceBlockAt(world);
            if (ExternalSnowShare is not null)
                snowy = ExternalSnowShare(world) >= 0.45f;
        }
        else
        {
            (long ux, long uy, long uz) = PlayerFooting.UnderfootCell(world);
            VoxelReadout read = engine.Voxel.Read(new VoxelReadRequest(Session, new Rusty.Engine.VoxelAddress(ux, uy, uz)));
            block = read.Present ? (BlockId)read.MaterialSlot : BlockId.Stone;
        }

        return WalkerFootsteps.ClassifySurface(block, Footing.Kind, inWaterNow, snowy);
    }

    /// <summary>
    /// Runs shared <see cref="BodyRecovery"/> when the Engine refuses a step with unresolved penetration:
    /// prefers the nearest permitted spot (remembered place-coordinate spot, nearby rings, or room above),
    /// strips only velocity into the obstacle via <see cref="BodyRecovery.AdjustMotion"/>, and holds safely
    /// with throttled retries when no safe spot exists (#13193).
    /// </summary>
    private void Recover(
        EngineCallException refusal,
        ReadOnlyMemory<CharacterObstacle> obstacles,
        in CharacterMotion before,
        float elapsedSeconds)
    {
        WorldOriginReadout origin = away is null
            ? engine.WorldOrigin.Read(new WorldOriginReadRequest(Session))
            : default;
        WorldsBarriers barriers = RecoveryBarriers?.Invoke() ?? new WorldsBarriers(engine.Spatial, Session);
        WalkGround ground = cachedRecoveryGround is not null && ReferenceEquals(cachedRecoveryGround.Barriers, barriers)
            ? cachedRecoveryGround
            : (cachedRecoveryGround = new WalkGround(barriers));

        float height = PlayerBody.Height(before.Stance);
        BodySize body = new(controllerConfig.Shape.Radius, height);
        Vector3 currentFeetScene = PlayerRecovery.ToFeet(playerLocal, height);

        Vector3 ToScene(Spot spot) => away is null
            ? new Vector3(
                (float)(spot.Feet.X - (double)origin.CellX),
                (float)(spot.Feet.Y - (double)origin.CellY),
                (float)(spot.Feet.Z - (double)origin.CellZ))
            : spot.Feet;

        Spot ToSpot(Vector3 sceneFeet) => away is null
            ? new Spot(
                currentPlace,
                new Vector3(
                    (float)(sceneFeet.X + (double)origin.CellX),
                    (float)(sceneFeet.Y + (double)origin.CellY),
                    (float)(sceneFeet.Z + (double)origin.CellZ)),
                camera.Look.YawRadians)
            : new Spot(currentPlace, sceneFeet, camera.Look.YawRadians);

        Spot current = ToSpot(currentFeetScene);
        bool collidersPending = away is null && !terrain.IsResident(playerGlobal.FloorVoxel());
        ulong groundRevision = ComputeRecoveryGroundRevision();
        NoteRecentlyPlacedPieceVolumes();
        int sceneClosedCount = ProjectClosedVolumesToScene(origin);

        RecoveryResult result = recovery.Recover(
            ground,
            in current,
            in before,
            body,
            controllerConfig.Shape.ContactSkin,
            ToScene,
            ToSpot,
            obstacles,
            collidersPending,
            refusal,
            elapsedSeconds,
            groundRevision,
            sceneClosedCount > 0 ? closedSceneBuffer.AsMemory(0, sceneClosedCount) : ReadOnlyMemory<ClosedVolume>.Empty);

        lastRecoveryResult = result;
        if (result.Moved && result.Spot is Spot recovered)
        {
            recoveries++;
            Vector3 recoveredFeetScene = ToScene(recovered);
            playerLocal = PlayerRecovery.ToCapsuleCentre(recoveredFeetScene, height, controllerConfig.Shape.ContactSkin);
            motion = result.Motion;
            climbHeld = false;
            jumpPending = false;
            impulsePending = false;
            pendingCombatImpulse = Vector3.Zero;
            pendingMoveShove = Vector3.Zero;
            playerGlobal = away is null
                ? PlayerWorldPosition.FromLocal(origin, playerLocal)
                : PlayerWorldPosition.FromWorld(playerLocal);
            camera.Cut();
            bodyMotion.Cut();
            lastRecovery = $"moved clear ({result.Report.Source}) from {PlayerInputDiagnostics.Format(currentFeetScene)} to {PlayerInputDiagnostics.Format(recoveredFeetScene)}: {result.Report.Reason}";
            return;
        }

        lastRecovery = $"{result.Outcome} at {PlayerInputDiagnostics.Format(currentFeetScene)}: {result.Report.Reason}";
        if (result.FirstNotice)
        {
            PublishNotice(result.Report.Reason);
        }
    }

    /// <summary>Records an axis-aligned world-space volume of terrain or built geometry that just closed over the player (#13264).</summary>
    internal void NoteClosedWorldVolume(Vector3 minWorld, Vector3 maxWorld)
    {
        Vector3 lo = Vector3.Min(minWorld, maxWorld);
        Vector3 hi = Vector3.Max(minWorld, maxWorld);
        for (int i = 0; i < closedBoxCount; i++)
        {
            ClosedWorldBox existing = closedWorldBoxes[i];
            if (existing.MinWorld == lo && existing.MaxWorld == hi)
                return;
        }

        if (closedBoxCount < ClosedVolumeCapacity)
        {
            closedWorldBoxes[closedBoxCount++] = new ClosedWorldBox(lo, hi);
        }
        else
        {
            closedWorldBoxes[closedBoxWriteCursor] = new ClosedWorldBox(lo, hi);
            closedBoxWriteCursor = (closedBoxWriteCursor + 1) % ClosedVolumeCapacity;
        }
    }

    /// <summary>Records an axis-aligned scene-space volume that just closed over the player (e.g. inside a separate space, #13264).</summary>
    internal void NoteClosedSceneVolume(Vector3 minScene, Vector3 maxScene)
    {
        if (away is not null)
        {
            NoteClosedWorldVolume(minScene, maxScene);
            return;
        }

        WorldOriginReadout origin = engine.WorldOrigin.Read(new WorldOriginReadRequest(Session));
        Vector3 shift = new(origin.CellX, origin.CellY, origin.CellZ);
        NoteClosedWorldVolume(minScene + shift, maxScene + shift);
    }

    private void OnTerrainEdited(IReadOnlyList<TerrainVoxelEdit> committed)
    {
        if (away is not null || committed.Count == 0) return;
        Vector3 playerWorld = WorldPosition;
        float maxDistSq = ClosedVolumeTrackRadiusMetres * ClosedVolumeTrackRadiusMetres;
        for (int i = 0; i < committed.Count; i++)
        {
            TerrainVoxelEdit edit = committed[i];
            Vector3 lo = new(edit.Address.X, edit.Address.Y, edit.Address.Z);
            Vector3 hi = new(edit.Address.X + 1f, edit.Address.Y + 1f, edit.Address.Z + 1f);
            bool solid = BlockRegistry.TryGetBySlot(edit.Material, out BlockDefinition block) && block.Collidable;
            if (!solid)
            {
                RemoveClosedWorldBox(lo, hi);
                continue;
            }

            Vector3 centre = (lo + hi) * 0.5f;
            if (Vector3.DistanceSquared(centre, playerWorld) <= maxDistSq)
            {
                NoteClosedWorldVolume(lo, hi);
            }
        }
    }

    private void RemoveClosedWorldBox(Vector3 lo, Vector3 hi)
    {
        for (int i = 0; i < closedBoxCount; i++)
        {
            if (closedWorldBoxes[i].MinWorld == lo && closedWorldBoxes[i].MaxWorld == hi)
            {
                closedWorldBoxes[i] = closedWorldBoxes[--closedBoxCount];
                return;
            }
        }
    }

    private void NoteRecentlyPlacedPieceVolumes()
    {
        if (away is not null || Pieces is not { } built) return;
        long rev = built.Set.Revision;
        if (rev == lastObservedPiecesRevision) return;
        lastObservedPiecesRevision = rev;

        Vector3 playerWorld = WorldPosition;
        float halfHeight = PlayerBody.Height(motion.Stance) * 0.5f;
        float radius = controllerConfig.Shape.Radius;
        Vector3 bodyMin = new(playerWorld.X - radius - 0.5f, playerWorld.Y - halfHeight - 0.5f, playerWorld.Z - radius - 0.5f);
        Vector3 bodyMax = new(playerWorld.X + radius + 0.5f, playerWorld.Y + halfHeight + 0.5f, playerWorld.Z + radius + 0.5f);

        IReadOnlyList<Building.PlacedPiece> all = built.Set.Pieces;
        for (int i = 0; i < all.Count; i++)
        {
            Building.PlacedPiece piece = all[i];
            if (Vector3.DistanceSquared(piece.Anchor, playerWorld) > 36f) continue;
            foreach ((Vector3 centre, Vector3 half) in Building.PieceGeometry.Bounds(piece))
            {
                Vector3 lo = centre - half;
                Vector3 hi = centre + half;
                if (hi.X >= bodyMin.X && lo.X <= bodyMax.X
                    && hi.Y >= bodyMin.Y && lo.Y <= bodyMax.Y
                    && hi.Z >= bodyMin.Z && lo.Z <= bodyMax.Z)
                {
                    NoteClosedWorldVolume(lo, hi);
                }
            }
        }
    }

    private int ProjectClosedVolumesToScene(in WorldOriginReadout origin)
    {
        if (closedBoxCount == 0) return 0;
        Vector3 shift = away is null ? new Vector3(origin.CellX, origin.CellY, origin.CellZ) : Vector3.Zero;
        for (int i = 0; i < closedBoxCount; i++)
        {
            ClosedWorldBox box = closedWorldBoxes[i];
            closedSceneBuffer[i] = new ClosedVolume(box.MinWorld - shift, box.MaxWorld - shift);
        }
        return closedBoxCount;
    }

    private bool PlayerOverlapsAnyClosedBox()
    {
        Vector3 playerWorld = WorldPosition;
        float halfHeight = PlayerBody.Height(motion.Stance) * 0.5f;
        float radius = controllerConfig.Shape.Radius + 0.05f;
        Vector3 bodyMin = new(playerWorld.X - radius, playerWorld.Y - halfHeight, playerWorld.Z - radius);
        Vector3 bodyMax = new(playerWorld.X + radius, playerWorld.Y + halfHeight, playerWorld.Z + radius);
        for (int i = 0; i < closedBoxCount; i++)
        {
            ClosedWorldBox box = closedWorldBoxes[i];
            if (box.MaxWorld.X >= bodyMin.X && box.MinWorld.X <= bodyMax.X
                && box.MaxWorld.Y >= bodyMin.Y && box.MinWorld.Y <= bodyMax.Y
                && box.MaxWorld.Z >= bodyMin.Z && box.MinWorld.Z <= bodyMax.Z)
            {
                return true;
            }
        }
        return false;
    }

    private ulong ComputeRecoveryGroundRevision()
    {
        if (away is not null)
        {
            return debugRoom is DebugRoomSession room ? (ulong)room.EditCount : 0UL;
        }

        ulong rev = terrain.EditRevision;
        rev = unchecked((rev * 31UL) + (ulong)terrain.ResidencyRevision);
        rev = unchecked((rev * 31UL) + (ulong)terrain.StaticCollisionRevision);
        if (Pieces is { } built)
        {
            rev = unchecked((rev * 31UL) + (ulong)built.Set.Revision);
        }

        return rev;
    }

    /// <summary>
    /// Whether a swimmer leaves the water this step (#11484), walking or climbing as on land: pressing forward at a ledge within a
    /// step walks out onto it, and the climb action takes hold of a face from the water as from the ground (within the stamina
    /// rule). The swim holds a body at the surface and never steps or takes hold, so a rim level with the water, or a little
    /// above it, held a swimmer in for good.
    /// </summary>
    private bool LeavesWater(PlayerInputFrame frame, Vector3 lookForward, ClimbGrip grip)
    {
        if (frame.PlanarIntent.Y > 0f && climb.StepsOut(Session, playerGlobal, motion.Stance, lookForward)) return true;
        if (jumpPending || grip == ClimbGrip.None) return false;
        return climbsNaturalRock
            ? climb.TryClimbNatural(Session, playerLocal, motion.Stance, lookForward, frame.PlanarIntent.Y, grip, out _)
            : climb.TryClimb(Session, playerGlobal, playerLocal, motion.Stance, lookForward, frame.PlanarIntent.Y, grip, out _);
    }

    /// <summary>
    /// Composes the Engine controller command for one step using <see cref="MovePlan"/> from <see cref="OnFoot"/>
    /// and <see cref="SwimPlan"/> from <see cref="InWater"/>: swimming with single-application current carry,
    /// fixture draw when seized, climbing when holding a face, else walking/wading on foot.
    /// </summary>
    private CharacterControllerCommand BuildCommand(
        PlayerInputFrame body,
        in MovePlan plan,
        bool swimming,
        in SwimPlan swimPlan,
        Vector3? seizedDraw,
        bool climbing,
        CharacterMovementRequest climbMovement,
        float stepSeconds,
        ulong sequence)
    {
        float yaw = camera.Look.YawRadians;
        if (swimming)
        {
            return new CharacterControllerCommand(
                swimPlan.Movement,
                plan.Wish, yaw, jumpPending, body.JumpHeld,
                plan.CrouchRequested, swimPlan.Carries,
                plan.ExternalImpulse, stepSeconds, sequence);
        }

        // Seized by a fixture (#10963): no way of their own, no jump, drawn toward its hold.
        if (seizedDraw is Vector3 drawn)
        {
            return new CharacterControllerCommand(
                Vector2.Zero, yaw, false, false, plan.CrouchRequested, drawn, Vector3.Zero, stepSeconds, sequence);
        }

        if (climbing)
        {
            return new CharacterControllerCommand(
                climbMovement, plan.Wish, yaw, jumpPending, body.JumpHeld,
                plan.CrouchRequested, Vector3.Zero, plan.ExternalImpulse, stepSeconds, sequence);
        }

        return new CharacterControllerCommand(
            plan.Wish, yaw, jumpPending, body.JumpHeld, plan.CrouchRequested,
            plan.ExternalVelocity, plan.ExternalImpulse, stepSeconds, sequence);
    }

    /// <summary>Home, or the ground of the home column if something now stands there; if neither has room the player stays put.</summary>
    private void MoveHome() => Teleport(spawn.WorldX, spawn.WorldY, spawn.WorldZ);

    /// <summary>
    /// Keeps the player inside the world's bounds (#9817): wherever a step, a teleport or a restored
    /// session put them, past a bound they are stood back where they last stood inside, or at home if
    /// they never have.
    /// </summary>
    private void HoldInBounds(long step)
    {
        if (Bound is not { } bound) return;
        if (bound(playerGlobal.WorldX, playerGlobal.WorldZ) is var side && side == BoundSide.Open)
        {
            lastInBounds = playerGlobal;
            return;
        }

        TurnedBack = (side, step);
        TurnBacks++;
        if (lastInBounds is PlayerWorldPosition back) Place(back);
        else MoveHome();
    }

    /// <summary>Whether a world point lies inside the world's bounds (#9817); everywhere does in a world without them.</summary>
    internal bool InBounds(double x, double z) => Bound?.Invoke(x, z) is null or BoundSide.Open;

    /// <summary>The capsule centre of a player in <paramref name="stance"/> with their feet at a height.</summary>
    private static PlayerWorldPosition StandingAt(double x, double feetY, double z, CharacterStance stance = CharacterStance.Standing) =>
        PlayerWorldPosition.FromWorld(x, feetY + (PlayerBody.Height(stance) / 2f) + PlayerConstants.SpawnClearance, z);

    /// <summary>
    /// Authoritative overworld feet spot where the current session resumes on reload:
    /// queried from <see cref="Locations.ContinuationSpotOf"/> when <see cref="WorldLocations"/> is bound,
    /// falling back to the player's current overworld spot or <see cref="SeparateSpace.Return"/> (#13267, #13416).
    /// </summary>
    internal Spot ContinuationOverworldSpot
    {
        get
        {
            if (WorldLocations?.PlayerContinuationSpot is Spot authoritative)
            {
                return new Spot(PlayerRecovery.OverworldPlace, authoritative.Feet, authoritative.Yaw);
            }

            PlayerWorldPosition at = away?.Return ?? playerGlobal;
            double feetY = away is null
                ? WorldFeetPosition.Y
                : at.WorldY - (PlayerBody.Height(CharacterStance.Standing) / 2f);
            return new Spot(
                PlayerRecovery.OverworldPlace,
                new Vector3((float)at.WorldX, (float)feetY, (float)at.WorldZ),
                (float)camera.Look.YawRadians);
        }
    }

    /// <summary>
    /// What a session leaves for the next. A player in a separate space is saved at their authoritative
    /// outermost-ground continuation spot (<see cref="Locations.ContinuationSpotOf"/>), so a session that ends
    /// inside a dungeon continues at its entrance (#13416).
    /// </summary>
    private PlayerContinuation Continuation()
    {
        double saveX;
        double saveFeetY;
        double saveZ;
        bool inApart = away is not null || WorldLocations?.IsPlayerInApartPlace == true;
        if (inApart && WorldLocations?.PlayerContinuationSpot is Spot authoritative)
        {
            // Keep double-precision overworld return coordinates when authoritative ContinuationSpot matches away.Return,
            // otherwise honour explicit / nested Locations continuation spot directly (#13416).
            if (away is SeparateSpace space
                && Vector3.DistanceSquared(
                    authoritative.Feet,
                    new Vector3((float)space.Return.WorldX, (float)(space.Return.WorldY - (PlayerBody.Height(CharacterStance.Standing) / 2f)), (float)space.Return.WorldZ)) < 0.05f)
            {
                saveX = space.Return.WorldX;
                saveFeetY = space.Return.WorldY - (PlayerBody.Height(CharacterStance.Standing) / 2f);
                saveZ = space.Return.WorldZ;
            }
            else
            {
                saveX = authoritative.Feet.X;
                saveFeetY = authoritative.Feet.Y;
                saveZ = authoritative.Feet.Z;
            }
        }
        else
        {
            PlayerWorldPosition at = away?.Return ?? playerGlobal;
            saveX = at.WorldX;
            saveFeetY = away is null ? WorldFeetPosition.Y : at.WorldY - (PlayerBody.Height(CharacterStance.Standing) / 2f);
            saveZ = at.WorldZ;
        }

        PlayerDefeatState vitals = Vitals.State;
        OnFootState footState = !inApart ? onFoot.Read() : new OnFootState(CharacterStance.Standing, StandWaits: false);
        WaterSaveState waterState = !inApart ? inWater.Read() : new WaterSaveState(WaterState.Dry, 0f, AirwaysSubmerged: false, Swimming: false);
        RecoveryState recState = !inApart
            ? recovery.Read()
            : new RecoveryState(null, null, CharacterStance.Standing, Held: false, Last: null);
        bool saveSound = recState.LastSound is Spot sound
            && string.Equals(sound.Place, PlayerRecovery.OverworldPlace, StringComparison.Ordinal)
            && double.IsFinite(sound.Feet.X) && double.IsFinite(sound.Feet.Y) && double.IsFinite(sound.Feet.Z)
            && float.IsFinite(sound.Yaw)
            && Math.Abs(sound.Feet.X) <= TerrainConstants.MaximumCoordinateMagnitude
            && Math.Abs(sound.Feet.Y) <= TerrainConstants.MaximumCoordinateMagnitude
            && Math.Abs(sound.Feet.Z) <= TerrainConstants.MaximumCoordinateMagnitude;
        Spot savedSound = saveSound ? recState.LastSound!.Value : default;
        return new PlayerContinuation(
            saveX, saveFeetY, saveZ,
            camera.Look.YawRadians, camera.Look.PitchRadians,
            vitals.Health, vitals.Defeats, Progress.Experience, Progress.ItemsCollected,
            footState.Stance,
            footState.Stance == CharacterStance.Crouched && footState.StandWaits,
            saveSound,
            saveSound ? savedSound.Feet.X : 0d,
            saveSound ? savedSound.Feet.Y : 0d,
            saveSound ? savedSound.Feet.Z : 0d,
            saveSound ? savedSound.Yaw : 0f,
            saveSound ? recState.LastSoundStance : CharacterStance.Standing,
            recState.Held,
            waterState.State,
            waterState.CurrentExposure,
            waterState.AirwaysSubmerged,
            waterState.Swimming);
    }

    /// <summary>
    /// Applies a saved session. Progress always carries over. A player saved while down comes back
    /// at home at full health, as a respawn would have brought them; otherwise they stand where
    /// they were (in their saved stance and water state), if their body still fits there.
    /// </summary>
    private (OnFootState? Foot, RecoveryState? Recovery, WaterSaveState? Water, LookState? Look) Continue(PlayerContinuation saved)
    {
        Progress.Restore(saved.Experience, saved.ItemsCollected);
        if (saved.Health <= 0)
        {
            Vitals.Restore(Vitals.MaximumHealth, saved.Defeats);
            relocatedHomeOnContinue = true;
            continuation.Applied = "progress; down, so home at full health";
            return (null, null, null, null);
        }

        Vitals.Restore(saved.Health, saved.Defeats);
        // A session that ended in a cave under the world resumes there (#10889): its cave is made ready first.
        PrepareUnderground?.Invoke(new Vector3((float)saved.FeetX, (float)saved.FeetY, (float)saved.FeetZ));
        PlayerWorldPosition placed = StandingAt(saved.FeetX, saved.FeetY, saved.FeetZ, saved.Stance);
        if (!Fits(placed, saved.Stance))
        {
            relocatedHomeOnContinue = true;
            continuation.Applied = "progress and vitals; position blocked, so home";
            return (null, null, null, null);
        }

        playerGlobal = placed;
        LookState restoredLook = new((float)saved.YawRadians, (float)saved.PitchRadians);
        continuation.Applied = "position, look, stance, water, vitals and progress";
        return (
            saved.ToOnFootState(),
            saved.ToRecoveryState(
                PlayerRecovery.OverworldPlace,
                controllerConfig.Shape.Radius,
                PlayerConstants.StandingHeight,
                PlayerConstants.CrouchedHeight),
            saved.ToWaterSaveState(),
            restoredLook);
    }

    /// <summary>
    /// Smooth ground stands up to half a voxel off its cubic material: a column whose surface rounds
    /// up holds a solid voxel just above where the feet rest on the dual-contoured surface.
    /// </summary>
    private const double SmoothGroundAllowance = 0.5;

    /// <summary>Whether a body in <paramref name="stance"/> at this position is inside the world and clear of every collidable block below its feet's allowance.</summary>
    private bool Fits(PlayerWorldPosition position, CharacterStance stance = CharacterStance.Standing)
    {
        double radius = controllerConfig.Shape.Radius;
        double halfHeight = PlayerBody.Height(stance) / 2d;
        long limit = terrain.Recipe.Radius;
        if (Math.Abs(position.WorldX) + radius >= limit || Math.Abs(position.WorldZ) + radius >= limit)
        {
            return false;
        }

        for (long x = (long)Math.Floor(position.WorldX - radius); x <= (long)Math.Floor(position.WorldX + radius); x++)
        {
            for (long y = (long)Math.Floor(position.WorldY - halfHeight + SmoothGroundAllowance); y <= (long)Math.Floor(position.WorldY + halfHeight); y++)
            {
                for (long z = (long)Math.Floor(position.WorldZ - radius); z <= (long)Math.Floor(position.WorldZ + radius); z++)
                {
                    if (BlockRegistry.TryGetBySlot(terrain.MaterialAt(new TerrainVoxelAddress(x, y, z)), out BlockDefinition block)
                        && block.Collidable)
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private bool OverlapsVoxel(TerrainVoxelAddress voxel)
    {
        double halfHeight = PlayerBody.Height(motion.Stance) / 2d;
        float radius = controllerConfig.Shape.Radius;
        return (playerGlobal.WorldX - radius) < voxel.X + 1L
            && (playerGlobal.WorldX + radius) > voxel.X
            && (playerGlobal.WorldY - halfHeight) < voxel.Y + 1L
            && (playerGlobal.WorldY + halfHeight) > voxel.Y
            && (playerGlobal.WorldZ - radius) < voxel.Z + 1L
            && (playerGlobal.WorldZ + radius) > voxel.Z;
    }

    /// <summary>Stamina regained when bracing with the Steady Footing technique (#11785 R11785-9).</summary>
    internal const float SteadyFootingStamina = 12f;

    /// <summary>Shared eligibility check for Steady Footing used identically by hotbar preview and execution (#12729 R12729-1).</summary>
    internal string? WouldRefuseSteadyFooting()
    {
        if (Stamina.Numbed) return "steady footing refused: stamina is numbed";
        if (Stamina.Full) return "steady footing refused: stamina is already full";
        return null;
    }

    /// <summary>Braces stance to recover stamina and break exhaustion (#11785 R11785-9).</summary>
    internal (bool Applied, string Message) SteadyFooting()
    {
        if (WouldRefuseSteadyFooting() is string refusal) return (false, refusal);
        float gained = Stamina.Recover(SteadyFootingStamina);
        ui.PublishPlayer(ToUiFacts());
        return (true, $"steady footing: braced stance (+{Math.Round(gained)} stamina)");
    }

    private Vector3 EyePosition() => camera.EyesFromCentre(playerLocal, CurrentBodySize, motion.Stance);

    private ViewClearance CurrentViewClearance()
    {
        float? waterY = null;
        if (!aboard && float.IsFinite(lastSwimStep.WaterSurfaceY))
        {
            waterY = lastSwimStep.WaterSurfaceY;
        }
        else if (away is null && !aboard && water.LastSample is Water.WaterSample sample && sample.Wet && !sample.Ice)
        {
            waterY = (float)(sample.Top - playerGlobal.WorldY) + playerLocal.Y;
        }
        return new ViewClearance(RecoveryBarriers?.Invoke(), waterY);
    }

    private void PublishCamera(bool worldHeld = false)
    {
        camera.Publish(
            EyePosition(),
            input.FpsInput,
            cameraSampleTimeSeconds,
            updateCount,
            bodyMotion.ViewOffset,
            CurrentViewClearance(),
            worldHeld);
    }

    private PlayerUiFacts ToUiFacts() => new(
        playerGlobal.WorldX,
        playerGlobal.WorldY + PlayerBody.EyeOffset(motion.Stance),
        playerGlobal.WorldZ,
        Angles.ToDegrees(camera.Look.YawRadians),
        Angles.ToDegrees(camera.Look.PitchRadians),
        motion.Grounded,
        motion.Stance == CharacterStance.Crouched)
    {
        Health = Vitals.State.Health,
        MaximumHealth = Vitals.MaximumHealth,
        Defeats = Vitals.State.Defeats,
        Experience = Progress.Experience,
        Level = Progress.Level,
        NextLevelExperience = Progress.Level < CharacterRules.MaximumLevel
            ? ProgressionRules.ExperienceForLevel(Progress.Level + 1)
            : 0,
        Might = Sheet.Attributes.Might,
        Agility = Sheet.Attributes.Agility,
        Vitality = Sheet.Attributes.Vitality,
        Will = Sheet.Attributes.Will,
        ItemsCollected = Progress.ItemsCollected,
        Stamina = Stamina.Current,
        MaximumStamina = Stamina.Maximum,
        Exhausted = Stamina.Exhausted,
        Climbing = climbHeld,
        HitsTaken = Vitals.HitsTaken,
        Submerged = headSubmerged,
        SporeMarkSeconds = Hazards.Spores.Left,
        InSeparateSpace = away is not null,
        SporeMarkShare = Hazards.Spores.Share,
        Seized = Hazards.SeizedBy is not null,
        SeizedStruggle = Hazards.Struggle,
        NumbSeconds = Hazards.NumbSeconds,
        Building = away is null ? Pieces?.HudLine ?? string.Empty : string.Empty,
        Footing = Footing.Kind == FootingKind.Normal ? string.Empty : Footing.ToString(),
        LastEditNotice = LastEditNotice,
        EditNoticeSequence = EditNoticeSequence,
        DebugRoom = debugRoom?.Spec.Id ?? string.Empty,
        Guideline = GuidelineHud?.Invoke() ?? string.Empty,
        Combat = CombatHud?.Invoke() ?? string.Empty,
        AimingThroughSights = AimingThroughSights,
        WeaponReady = WeaponReadyReader?.Invoke() ?? true,
        OnController = input.LastGameplayOnController,
        UseKeyLabel = input.Controls.Label(WanderingControls.Use, false),
        UseControllerLabel = input.Controls.Label(WanderingControls.Use, true),
    };

    private FootingSample ResolveFooting()
    {
        Vector3 feet = WorldFeetPosition;
        if (debugRoom is DebugRoomSession room)
            return room.FootingAt(feet);

        FootingSample best = FootingSample.Normal;
        if (away is null)
        {
            Water.WaterSample sample = water.LastSample ?? terrain.Water.Sample(feet.X, feet.Z);
            best = FootingSample.Stronger(best, PlayerFooting.FromOverworldWater(sample.Wet, sample.Ice, sample.Top, feet.Y));
            if (best.Kind == FootingKind.Ice) return best;

            (long ux, long uy, long uz) = PlayerFooting.UnderfootCell(feet);
            TerrainVoxelAddress underfoot = new(ux, uy, uz);
            best = FootingSample.Stronger(best, PlayerFooting.FromBlock((BlockId)terrain.MaterialAt(underfoot)));
        }
        else
        {
            (long ux, long uy, long uz) = PlayerFooting.UnderfootCell(feet);
            Rusty.Engine.VoxelAddress underfoot = new(ux, uy, uz);
            VoxelReadout read = engine.Voxel.Read(new VoxelReadRequest(Session, underfoot));
            if (read.Present)
                best = FootingSample.Stronger(best, PlayerFooting.FromBlock((BlockId)read.MaterialSlot));
        }

        if (ExternalFooting is not null)
            best = FootingSample.Stronger(best, ExternalFooting(feet, away is not null));

        return best;
    }

    private void NoteTerrainEditOutcome(TerrainWorldEditResult result)
    {
        if (result is TerrainWorldEditRejected { Rejection: TerrainEditRejected rejection }
            && rejection.Reason is TerrainEditRejectionReason.Unyielding or TerrainEditRejectionReason.TooHard)
        {
            LastEditNotice = rejection.Detail ?? (rejection.Reason == TerrainEditRejectionReason.Unyielding
                ? "Ancient masonry does not yield to your tool."
                : "That material is too hard for this tool.");
            EditNoticeSequence++;
        }
    }

    private void PublishRuntimeComponent()
    {
        entityWorld.Set(playerEntity, RuntimeComponent, new PlayerRuntimeComponent(
            playerGlobal.WorldX,
            playerGlobal.WorldY,
            playerGlobal.WorldZ,
            Angles.ToDegrees(camera.Look.YawRadians),
            Angles.ToDegrees(camera.Look.PitchRadians),
            motion.Grounded,
            motion.Stance == CharacterStance.Crouched));
    }

    private void EnsureStarted()
    {
        if (!started)
        {
            throw new InvalidOperationException("CraftSurvive player has not started.");
        }
    }
}

/// <summary>What a playtest observation reads of the player.</summary>
internal readonly record struct PlayerObservation(
    Vector3 Feet,
    double YawDegrees,
    double PitchDegrees,
    bool Grounded,
    bool Crouched,
    int Health,
    int MaximumHealth,
    int Level,
    ulong KeyEvents,
    ulong Updates);

internal readonly record struct PlayerRuntimeComponent(
    double X,
    double Y,
    double Z,
    double YawDegrees,
    double PitchDegrees,
    bool Grounded,
    bool Crouched);

/// <summary>A separate space the player has gone into, and where they left the open world.</summary>
internal sealed record SeparateSpace(SpatialSession Session, PlayerWorldPosition Return);
