using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Rpg;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Developing;
using RustyWorlds.Holding;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Outcome of advancing <see cref="WanderingFighting"/> by one simulation step (#13109, #13193, #13194).</summary>
internal readonly record struct FightingStepOutcome(
    bool ActiveWindow,
    bool HitPeak,
    Vector3 PlayerPush,
    bool GuardRose,
    bool GuardBroke,
    HeldStep Held = default,
    WeaponDefinition? ActiveWindowWeapon = null,
    bool ActiveWindowStrikesOwned = false,
    Vector3 PlayerShove = default);

/// <summary>Inputs for resolving a player melee swing or <c>#12145</c> physical ballistic impact on the shared 9-step road.</summary>
internal readonly record struct PlayerHitRequest(
    string TargetName,
    int? TargetCreatureId,
    WeaponDefinition Weapon,
    AttackProfile Attack,
    DefenceProfile Defence,
    int Roll,
    Vector3 FromWorld,
    Vector3 HitWorld,
    Vector3 Aim,
    bool IsShot,
    bool CanMiss,
    bool IsBystander,
    float PushMetres,
    bool Heavy,
    ReelValues TargetReels,
    Func<int, (bool Died, string Summary)> ApplyHarm,
    ActorId? TargetActorId = null);

/// <summary>Result of resolving a player hit through <see cref="HitSteps{TOf}"/>.</summary>
internal readonly record struct PlayerHitResolution(
    bool Landed,
    bool Critical,
    bool Died,
    int Damage,
    HitDoes TargetReaction,
    Vector3 PushVector,
    string Summary);

/// <summary>Inputs for resolving an incoming creature strike against the player through shared <see cref="Guard"/> and <see cref="HitSteps{TOf}"/>.</summary>
internal readonly record struct IncomingStrikeRequest(
    int CreatureId,
    string StrikerName,
    AttackProfile Attack,
    DefenceProfile PlayerDefence,
    int Roll,
    Vector3 StrikerWorld,
    Vector3 PlayerFeetWorld,
    Vector3 PlayerForward,
    int PlayerMaximumHealth,
    bool PlayerCanBeHit,
    bool StrikerUnarmed,
    bool Heavy,
    float PushMetres,
    float GuardCost,
    int EquippedGuardBonus,
    Func<int, int> ApplyPlayerHarm,
    ActorId? StrikerActorId = null);

/// <summary>Result of resolving an incoming creature strike against the player.</summary>
internal readonly record struct IncomingStrikeResolution(
    bool Landed,
    bool Critical,
    bool Guarded,
    bool Parried,
    bool GuardBroke,
    int Damage,
    int HealthAfter,
    HitDoes PlayerReaction,
    string Reason);

/// <summary>Inputs for resolving a cave-ecology creature-vs-creature bite on the shared <see cref="HitSteps{TOf}"/> road.</summary>
internal readonly record struct CreatureBiteRequest(
    int StrikerId,
    string StrikerName,
    int DefenderId,
    string DefenderName,
    AttackProfile Attack,
    DefenceProfile DefenderDefence,
    int Roll,
    Vector3 StrikerWorld,
    Vector3 DefenderWorld,
    Vector3 Aim,
    float PushMetres,
    bool Heavy,
    ReelValues DefenderReels,
    Func<int, bool> ApplyHarm,
    ActorId? DefenderActorId = null);

/// <summary>Result of evaluating Wandering's roll and target rules for one roster actor met by <see cref="Strikes"/> (#13109).</summary>
internal readonly record struct LiveBlowPlan(
    bool Allowed,
    bool Hit,
    bool Critical,
    int Damage,
    string MissReason,
    string MissSummary,
    ReelValues TargetReels);

/// <summary>
/// Product-side bridge allowing <see cref="WanderingFighting"/>'s <see cref="IStrikeRules"/> to resolve
/// roster hits, bystander protection, non-roster breakables, and post-hit reactions once per <see cref="Strikes"/>
/// swing without coupling <c>WanderingFighting.cs</c> to creature/town modules (#13109 R13109-1).
/// </summary>
internal interface ILiveMeleeSink
{
    bool ShouldSpare(ActorId striker, ActorId met, WeaponDefinition weapon, Vector3 aim, int struckSoFar);
    LiveBlowPlan PlanBlow(ActorId striker, ActorId met, WeaponDefinition weapon, Vector3 aim);
    ReelValues ReelsFor(ActorId met, Actor actor);
    void OnActorStruck(ActorId striker, ActorId met, WeaponDefinition weapon, Vector3 aim, in LiveBlowPlan plan, in Impact<BlowAt> impact);
    void OnActorMissed(ActorId striker, ActorId met, WeaponDefinition weapon, Vector3 aim, in LiveBlowPlan plan);
    void CollectBreakables(string place, Vector3 near, float radius, List<Breakable> into);
    void OnBreakableStruck(ActorId striker, WeaponDefinition weapon, Breakable thing);
}

/// <summary>Result of resolving a creature-vs-creature bite through <see cref="HitSteps{TOf}"/>.</summary>
internal readonly record struct CreatureBiteResolution(
    bool Landed,
    bool Critical,
    bool Died,
    int Damage,
    HitDoes DefenderReaction,
    Vector3 PushVector);

/// <summary>Result of evaluating Wandering's blast damage rules for one roster actor reached by <see cref="Blasts"/> (#13111).</summary>
internal readonly record struct LiveBlastPlan(
    bool Allowed,
    bool IsPlayer,
    int Damage,
    float Share,
    string ChargeName,
    string MissReason,
    ActorId? By);

/// <summary>
/// Product-side bridge allowing <see cref="WanderingFighting"/>'s <see cref="IBlastRules"/> to resolve
/// Wandering's blast targeting, Patch's "only intended deaths" protection (sparing townspeople &amp; non-combat wildlife),
/// placed/chain-ignitable charges, terrain craters respecting <c>#11289</c> Ancient masonry, and smoke/cues (#13111).
/// </summary>
internal interface ILiveBlastSink
{
    Charge? ResolveCharge(string name);
    Attack? BuildThrowAttack(float speed, out string? refusal);
    bool OnThrowReleased(ActorId thrower, Attack attack);
    bool ShouldSpare(in Burst blast, ActorId met);
    LiveBlastPlan PlanBlastBlow(in Burst blast, ActorId met, float share);
    void OnActorBlasted(ActorId met, in LiveBlastPlan plan, in Impact<BlowAt> impact);
    void CollectBreakables(string place, Vector3 near, float radius, List<Breakable> into);
    bool TryStrikeBreakable(ActorId striker, Breakable thing);
    SetsOff? OnBreakableReached(in Burst blast, in Breakable thing, float share);
    void OnBlastWentOff(in Burst blast, ReadOnlySpan<BurstMet> met);
    IReadOnlyList<SavedPlacedCharge> SavePlacedCharges(out ulong nextOrdinal);
    void RestorePlacedCharges(IReadOnlyList<SavedPlacedCharge> saved, ulong nextOrdinal);
}

/// <summary>
/// Single product owner of Rusty Worlds' shared melee, blast, and combat road in Wandering Years (#13109, #13111):
/// owns <see cref="Doing"/> + <see cref="BlowTimes"/>, <see cref="Guard"/>, <see cref="HitSteps{TOf}"/>,
/// <see cref="Pressure"/>, <see cref="MeleeCircle"/>, <see cref="Strikes"/>, <see cref="Blasts"/>,
/// <see cref="StrikeLog"/>, <see cref="BlowsOverlay"/>, and <see cref="BlastsOverlay"/>.
/// <para>
/// Melee swings, <c>#12145</c> physical <see cref="BallisticsModule"/> impacts, and <c>#13111</c> black-powder
/// <see cref="Blasts"/> all flow through the same <see cref="HitSteps{TOf}"/> and <see cref="StrikeLog"/> while
/// preserving Patch's "only intended deaths" rule (<c>GameActors.Harm</c> stays the sole health mutator).
/// </para>
/// </summary>
internal sealed class WanderingFighting : IStrikeRules, IBlastRules
{
    // --- Guard tuning (named constants) ---
    internal const float MaxGuardBreath = 100f;
    internal const float GuardBreathRegenPerSecond = 26f;
    internal const float BaseGuardCoversDegrees = 60f;
    internal const float GuardBonusCoversPerPoint = 4f;
    internal const float BaseGuardHoldsSeconds = 5.0f;
    internal const float GuardBonusHoldsPerPoint = 0.6f;
    internal const float GuardRiseSeconds = 0.13f;
    internal const float GuardFallSeconds = 0.18f;
    internal const float GuardCountsFrom = 0.80f;
    internal const float GuardAgainBreath = 25f;

    /// <summary>Fresh-guard parry window when unarmed against weapons/claws (Patch 2026-12-25, docs/fighting-in-code.md).</summary>
    internal const float UnarmedParryWindowSeconds = 0.25f;
    internal const float UnarmedParryOpenSeconds = 1.20f;
    internal const float DefaultCreatureGuardCost = 22f;

    // --- Close-range black-powder burn step (docs/fighting-in-code.md) ---
    internal const float PowderBurnRangeMetres = 2.0f;
    internal const double PowderBurnBonusDamage = 3.0d;

    // --- Knockback & stagger thresholds ---
    internal const float HeavyPushThresholdMetres = 1.0f;
    internal const float PlayerKnockbackImpulsePerMetre = 2.6f;
    internal const float MaxPlayerKnockbackSpeed = 2.8f;
    internal const float MaxBlastPlayerKnockbackSpeed = 6.5f;
    internal const float OverlayReachMetres = 32f;
    internal const string ThrowChargeDeed = "throw-charge";
    private const float DefaultAttackStartHeightShare = 1.62f / 1.80f;
    private const float DegreesToRadians = MathF.PI / 180f;
    private const float MinimumHalfArcRadians = 0.05f;
    private static readonly float DefaultSinceFlinch = new DoingState().SinceFlinch;
    private static readonly Doing DownDoing = new() { State = new DoingState { Is = DoingIs.Down } };

    // --- Shared Pressure & MeleeCircle tuning ---
    private static readonly PressureValues PlayerPressureValues = new()
    {
        Pause = 1.6f,
        AtOnce = 2,
        Knows = 5.0f,
        UnknownLast = true,
        FirstMisses = false,
        Near = 2.5f,
        Apart = 0.8f,
        Patience = 2.0f,
    };

    private static readonly MeleeCircleTuning CreatureCircleTuning = new(
        Slots: 3,
        Gap: 0.9f,
        WaitMargin: 1.35f,
        Approach: 1.5f,
        KeepPace: 0.6f,
        PatienceSeconds: 2.5f);

    internal static readonly ReelValues PlayerReels = new()
    {
        Weight = 1.0f,
        FlinchStops = false,
        Flinches = 0.20f,
        Staggers = 0.65f,
        Pushed = 0.14f,
    };

    internal static readonly ReelValues DefaultCreatureReels = new()
    {
        Weight = 1.0f,
        Flinches = 0.28f,
        Staggers = 0.85f,
        Pushed = 0.14f,
    };

    private readonly Ledger? ledger;
    private readonly Func<Roster?>? getRoster;
    private readonly Func<Harm?>? getHarm;
    private readonly Func<Barriers?>? getBarriers;
    private readonly ActorId? playerId;
    private readonly Yields? yields;
    private readonly StrikeLog log;
    private readonly HitSteps<CombatExchange> steps;
    private readonly HitSteps<BlowAt> strikeSteps;
    private readonly HeldHands hands;
    private Doing standaloneDoing = new();
    private Guard playerGuard = new();
    private readonly Pressure playerPressure = new(PlayerPressureValues);
    private readonly MeleeCircle meleeCircle;
    private readonly Dictionary<int, Doing> creatureDoings = [];
    private readonly Dictionary<ActorId, Doing> unboundActorDoings = [];
    private readonly Dictionary<ActorId, Threat> actorThreats = [];
    private readonly Dictionary<int, Threat> standaloneThreats = [];
    private readonly Dictionary<ActorId, DoingState> pendingActorDoings = [];
    private readonly Dictionary<ActorId, List<UnderWayState>> pendingActorUnderWay = [];
    private readonly Dictionary<ActorOrigin, DoingState> pendingOriginDoings = [];
    private readonly Dictionary<ActorOrigin, List<UnderWayState>> pendingOriginUnderWay = [];
    private readonly Dictionary<ActorOrigin, ThreatState> pendingOriginThreats = [];
    private readonly Dictionary<ActorId, LiveBlowPlan> pendingStrikePlans = [];
    private readonly Dictionary<ActorId, LiveBlastPlan> pendingBlastPlans = [];
    private readonly List<Coming> comingBuffer = [];
    private readonly List<ActorId> pendingActorKeysBuffer = [];
    private ulong pendingStrikesNextDeed;

    private Barriers? boundBarriers;
    private Strikes? strikes;
    private Blasts? blasts;
    private BlowsOverlay? blowsOverlay;
    private Blasts? blastsOverlayOwner;
    private BlastsOverlay? blastsOverlay;

    private WeaponDefinition activeSwingWeapon = WeaponCatalog.Blade;
    private Vector3 activeSwingAim = -Vector3.UnitZ;
    private ActorId? activeSwingTarget;
    private float? activeSwingReachOverride;
    private bool activeSwingIsThrow;
    private float activeThrowSpeed;
    private bool strikesOwnsActiveSwing;
    private int struckActorsThisSwing;
    private int swingCount;
    private bool hitAnyThisSwing;
    private bool guardPressed;
    private float guardBreath = MaxGuardBreath;
    private int lastEquippedGuardBonus;

    /// <summary>
    /// Creates a <see cref="WanderingFighting"/> owner. Supplying <paramref name="ledger"/>, <paramref name="getRoster"/>,
    /// <paramref name="getHarm"/>, <paramref name="getBarriers"/>, and <paramref name="playerId"/> binds a live
    /// <see cref="RustyWorlds.Actors.Strikes"/> instance and <see cref="BlowsOverlay"/>; omitting them runs the same
    /// <see cref="Doing"/>, <see cref="Guard"/>, <see cref="HitSteps{TOf}"/>, <see cref="Pressure"/>, <see cref="MeleeCircle"/>,
    /// and <see cref="StrikeLog"/> in standalone unit tests.
    /// </summary>
    internal WanderingFighting(
        Ledger? ledger = null,
        Func<Roster?>? getRoster = null,
        Func<Harm?>? getHarm = null,
        Func<Barriers?>? getBarriers = null,
        Func<ActorId, string>? nameOfActor = null,
        Func<MeleeBody, Vector3, float, bool>? circleReachable = null,
        ActorId? playerId = null,
        Yields? yields = null)
    {
        this.ledger = ledger;
        this.getRoster = getRoster;
        this.getHarm = getHarm;
        this.getBarriers = getBarriers;
        this.playerId = playerId;
        this.yields = yields;
        log = new StrikeLog(nameOfActor ?? (id => id.ToString()));
        CircleReachable = circleReachable;
        meleeCircle = new MeleeCircle(
            CreatureCircleTuning,
            (target, point, radius) => CircleReachable?.Invoke(target, point, radius) ?? true);
        steps = BuildHitSteps();
        strikeSteps = BuildStrikeSteps();
        hands = new HeldHands(item => WeaponCatalog.HeldSpecFor(item, IsStockAttached?.Invoke(item ?? string.Empty) == true));
        hands.Equip(RustyWorlds.Actors.Hands.Right, WeaponCatalog.BladeId);
        standaloneDoing.Guard = playerGuard;
        standaloneDoing.GuardTakes = RustyWorlds.Actors.Hands.Right;
    }

    /// <summary>Optional predicate indicating whether a detachable shoulder stock is attached to a firearm (affects support-hand spec, #13194).</summary>
    internal Func<string, bool>? IsStockAttached { get; set; }

    /// <summary>Shared Rusty Worlds two-hand held-item transition owner (<see cref="RustyWorlds.Holding.HeldHands"/>, #13194).</summary>
    internal HeldHands Hands => hands;

    /// <summary>Optional shared <see cref="RustyWorlds.Actors.Yields"/> plumbed to <see cref="RustyWorlds.Actors.Strikes"/> (#13266).</summary>
    internal Yields? Yields => yields;

    /// <summary>Side-effect-free read of the right hand's current draw/swap/regrip/support state (#13194).</summary>
    internal HeldSample SampleRight => hands.Sample(RustyWorlds.Actors.Hands.Right, ActivePlayerDoing);

    /// <summary>Side-effect-free read of the left hand's current draw/swap/yield state (#13194).</summary>
    internal HeldSample SampleLeft => hands.Sample(RustyWorlds.Actors.Hands.Left, ActivePlayerDoing);

    /// <summary>Whether either hand is actively lowering, raising, or regripping (for waiting-world <see cref="RustyWorlds.Time.PlayTime"/>, #13194).</summary>
    internal bool IsChangingHands => hands.IsChanging;

    /// <summary>Whether the right-hand weapon is currently stowed (<see cref="HeldSample.IsStowed"/>, #13194).</summary>
    internal bool IsRightStowed => SampleRight.IsStowed;

    /// <summary>Whether the right-hand weapon stance is drawn/ready rather than stowed (#13194).</summary>
    internal bool WeaponReady => !SampleRight.IsStowed;

    /// <summary>Optional live spatial reachability predicate for <see cref="MeleeCircle"/> slots (wall &amp; floor check).</summary>
    internal Func<MeleeBody, Vector3, float, bool>? CircleReachable { get; set; }

    /// <summary>Optional live product bridge resolving roster targets, bystander rules, breakables, and post-hit cues for <see cref="Strikes"/> (#13109).</summary>
    internal ILiveMeleeSink? LiveMelee { get; set; }

    /// <summary>Optional live product bridge resolving black-powder blasts, throwing, chain ignition, and protection rules for <see cref="Blasts"/> (#13111).</summary>
    internal ILiveBlastSink? LiveBlastsSink { get; set; }

    /// <summary>Optional extra weapon-profile resolver (e.g. firearm bayonet/buttstock/pistol-whip profiles) for <see cref="Strikes.Restore"/> (#13157, #13182).</summary>
    internal Func<string, WeaponDefinition?>? ResolveExtraWeapon { get; set; }

    /// <summary>Optional authoritative first-person player gaze eye origin in scene coordinates for <see cref="IStrikeRules.OriginOf"/> (#13264).</summary>
    internal Func<Vector3?>? PlayerGazeEyes { get; set; }

    /// <summary>Optional sink for purely visual combat feedback cues forwarded to shared <see cref="BodyMotion.Trigger"/> (#13264).</summary>
    internal Action<BlowCue>? OnBlowCue { get; set; }

    /// <summary>True when the active swing was started via <see cref="Strikes.Begin"/> and is owned/resolved by <see cref="Strikes"/>.</summary>
    internal bool StrikesOwnsActiveSwing => strikesOwnsActiveSwing;

    /// <summary>True while the active <see cref="Strikes"/> action is throwing a powder charge (#13111).</summary>
    internal bool IsThrowing => activeSwingIsThrow && Busy;

    /// <summary>Requested/equipped player weapon definition (driven by <see cref="HeldHands.RequestedOf"/>, #13194).</summary>
    internal WeaponDefinition Equipped =>
        ResolveWeaponOrNull(WeaponCatalog.FromHeldRightId(hands.RequestedOf(RustyWorlds.Actors.Hands.Right)))
        ?? WeaponCatalog.Fists;

    /// <summary>Weapon currently shown in the right hand (<see cref="HeldHands.ShownOf"/>; swaps strictly while lowered, #13194).</summary>
    internal WeaponDefinition ShownWeapon =>
        ResolveWeaponOrNull(WeaponCatalog.FromHeldRightId(hands.ShownOf(RustyWorlds.Actors.Hands.Right)))
        ?? WeaponCatalog.Fists;

    /// <summary>Weapon currently ready to act in the right hand, or null while transitioning, stowed, or regripping (#13194).</summary>
    internal WeaponDefinition? ReadyWeapon => SampleRight.IsReady ? ShownWeapon : null;

    /// <summary>Weapon driving the active swing cadence (supports firearm bayonet/buttstock overrides).</summary>
    internal WeaponDefinition ActiveSwingWeapon => Busy ? activeSwingWeapon : ShownWeapon;

    /// <summary>
    /// Whether the right hand is ready to begin a deed requiring <paramref name="overrideNeeds"/> (or the shown weapon's
    /// default <see cref="WeaponCatalog.ActionHandsFor"/>) on the real <see cref="HeldHands"/> and <see cref="Doing"/> timeline (#13194).
    /// </summary>
    internal bool CanActRight(Hands? overrideNeeds = null)
    {
        EnsurePlayerGuardAttached();
        Doing doing = ActivePlayerDoing;
        string? shownId = hands.ShownOf(RustyWorlds.Actors.Hands.Right);
        bool stock = shownId is not null && IsStockAttached?.Invoke(shownId) == true;
        Hands needs = overrideNeeds ?? WeaponCatalog.ActionHandsFor(WeaponCatalog.FromHeldRightId(shownId), stock);

        // Carrying a UsesSupport rifle (Hands.Right) while wearing a cave lantern in OffHand must not soft-lock firing,
        // while still requiring both hands to be free in Doing (so left-hand casts block two-handed shots cleanly).
        if ((needs & RustyWorlds.Actors.Hands.Left) != 0
            && hands.ShownOf(RustyWorlds.Actors.Hands.Left) is not null
            && !hands.Sample(RustyWorlds.Actors.Hands.Left, doing).IsYielded)
        {
            return hands.CanAct(RustyWorlds.Actors.Hands.Right, doing, RustyWorlds.Actors.Hands.Right)
                && doing.IsFree(needs);
        }

        return hands.CanAct(RustyWorlds.Actors.Hands.Right, doing, needs);
    }

    /// <summary>Shared Rusty Worlds <see cref="Doing"/> state for the player (roster actor's <see cref="Doing"/> when bound to <see cref="Strikes"/>).</summary>
    internal Doing PlayerDoing => ActivePlayerDoing;

    /// <summary>Shared Rusty Worlds <see cref="Guard"/> state for the player.</summary>
    internal Guard PlayerGuard => playerGuard;

    /// <summary>Shared Rusty Worlds <see cref="Pressure"/> pacing attacks against the player.</summary>
    internal Pressure PlayerPressure => playerPressure;

    /// <summary>Shared Rusty Worlds <see cref="MeleeCircle"/> turn coordinator for surrounding melee foes.</summary>
    internal MeleeCircle Circle => meleeCircle;

    /// <summary>Shared Rusty Worlds nine-step <see cref="HitSteps{TOf}"/> pipeline.</summary>
    internal HitSteps<CombatExchange> Steps => steps;

    /// <summary>Current player guard breath [0..100].</summary>
    internal float GuardBreath => guardBreath;

    /// <summary>Normalized visual guard raise height [0..1] for first-person viewmodel presentation.</summary>
    internal float GuardHeight => playerGuard.Height;

    /// <summary>True while the player's guard is actively raised enough to block blows.</summary>
    internal bool IsGuarding => playerGuard.Counts(GuardValuesFor(lastEquippedGuardBonus));

    /// <summary>True while the player is flinching or staggered from an incoming blow.</summary>
    internal bool IsReeling => ActivePlayerDoing.Is is DoingIs.Flinch or DoingIs.Stagger;

    /// <summary>True while a swing (Windup/Active/Recovery) is under way or the player is reeling from a hit.</summary>
    internal bool Busy => ActivePlayerDoing.Is is DoingIs.Warning or DoingIs.Committed or DoingIs.Strike or DoingIs.Recovery or DoingIs.Flinch or DoingIs.Stagger;

    /// <summary>Current melee swing phase mapped directly from shared <see cref="Doing.Is"/>.</summary>
    internal MeleeSwingPhase Phase => ActivePlayerDoing.Is switch
    {
        DoingIs.Warning or DoingIs.Committed => MeleeSwingPhase.Windup,
        DoingIs.Strike => MeleeSwingPhase.Active,
        DoingIs.Recovery => MeleeSwingPhase.Recovery,
        _ => MeleeSwingPhase.Idle,
    };

    /// <summary>Elapsed seconds into the current swing, derived from <see cref="Doing.Is"/> and <see cref="Doing.Lasted"/>.</summary>
    internal float Elapsed => ActivePlayerDoing.Is switch
    {
        DoingIs.Warning or DoingIs.Committed => ActivePlayerDoing.Lasted,
        DoingIs.Strike => activeSwingWeapon.WindupSeconds + ActivePlayerDoing.Lasted,
        DoingIs.Recovery => activeSwingWeapon.WindupSeconds + activeSwingWeapon.ActiveSeconds + ActivePlayerDoing.Lasted,
        _ => 0f,
    };

    /// <summary>Total swings started in this session.</summary>
    internal int SwingCount => swingCount;

    /// <summary>True once the current swing has struck at least one target.</summary>
    internal bool HitAnyThisSwing => hitAnyThisSwing;

    /// <summary>Active shared <see cref="StrikeLog"/> inspected by <see cref="BlowsDebugModule"/>, <see cref="EveryGamesPages.Blows"/>, and <see cref="BlowsOverlay"/>.</summary>
    internal StrikeLog Log
    {
        get
        {
            EnsureStrikesBound();
            return log;
        }
    }

    /// <summary>Live <see cref="RustyWorlds.Actors.Strikes"/> instance when bound to <c>GameActors</c> and <c>WorldBarriers</c>.</summary>
    internal Strikes? LiveStrikes
    {
        get
        {
            EnsureStrikesBound();
            return strikes;
        }
    }

    /// <summary>Live <see cref="RustyWorlds.Actors.Blasts"/> instance paired with <see cref="LiveStrikes"/> (#13111).</summary>
    internal Blasts? LiveBlasts
    {
        get
        {
            EnsureStrikesBound();
            return blasts;
        }
    }

    /// <summary>Creates a lazy <see cref="IOverlay"/> named <c>"blows"</c> wrapping shared <see cref="BlowsOverlay"/> (#13109).</summary>
    internal IOverlay CreateOverlay() => new Overlay(
        "blows",
        "Recent melee and ballistic blows, hit arcs, and guard stops (RustyWorlds BlowsOverlay).",
        on =>
        {
            Roster? liveRoster = getRoster?.Invoke();
            if (liveRoster is null) return;
            blowsOverlay ??= new BlowsOverlay(log, liveRoster, OverlayReachMetres);
            ((IOverlay)blowsOverlay).Draw(on);
        });

    /// <summary>Creates a lazy <see cref="IOverlay"/> named <c>"blasts"</c> wrapping shared <see cref="BlastsOverlay"/> (#13111).</summary>
    internal IOverlay CreateBlastsOverlay() => new Overlay(
        "blasts",
        "Recent powder blasts, cover rays, reach rings, and burning fuses (RustyWorlds BlastsOverlay).",
        on =>
        {
            Roster? liveRoster = getRoster?.Invoke();
            Blasts? liveBlasts = LiveBlasts;
            if (liveRoster is null || liveBlasts is null) return;
            if (blastsOverlay is null || !ReferenceEquals(blastsOverlayOwner, liveBlasts))
            {
                blastsOverlayOwner = liveBlasts;
                blastsOverlay = new BlastsOverlay(liveBlasts, liveRoster, OverlayReachMetres);
            }
            ((IOverlay)blastsOverlay).Draw(on);
        });

    /// <summary>Begins a thrown powder charge through live <see cref="Strikes"/> + <see cref="Blasts"/> (#13111).</summary>
    internal bool BeginThrow(Vector3 aim, float speed)
    {
        EnsureStrikesBound();
        if (Busy || strikes is null || blasts is null || LiveBlastsSink is null) return false;
        if (playerId is not ActorId pid || !TryGetRosterActor(pid, out _)) return false;

        activeSwingAim = aim.LengthSquared() > 1e-6f ? Vector3.Normalize(aim) : -Vector3.UnitZ;
        activeSwingTarget = null;
        activeSwingReachOverride = null;
        activeSwingIsThrow = true;
        activeThrowSpeed = MathF.Max(1f, speed);
        pendingStrikePlans.Clear();
        struckActorsThisSwing = 0;
        hitAnyThisSwing = false;

        if (!strikes.Begin(pid, ThrowChargeDeed, activeSwingAim))
        {
            activeSwingIsThrow = false;
            return false;
        }
        playerGuard.Swings();
        strikesOwnsActiveSwing = true;
        return true;
    }

    /// <summary>Converts a Worlds knockback displacement vector (metres) into a bounded planar player velocity impulse.</summary>
    internal static Vector3 ComputePlayerKnockbackImpulse(Vector3 moveMetres, float maxSpeed = MaxPlayerKnockbackSpeed)
    {
        Vector3 planar = new(moveMetres.X, 0f, moveMetres.Z);
        float len = planar.Length();
        if (len <= 1e-4f) return Vector3.Zero;
        float speed = MathF.Min(maxSpeed, len * PlayerKnockbackImpulsePerMetre);
        return (planar / len) * speed;
    }

    /// <summary>Immediately puts <paramref name="weaponId"/> ready in the right hand with no draw transition (spawn, room enter, or setup, #13194).</summary>
    internal void EquipRightImmediate(string? weaponId)
    {
        string? held = WeaponCatalog.ToHeldRightId(weaponId);
        hands.Equip(RustyWorlds.Actors.Hands.Right, held);
        if (!Busy)
            activeSwingWeapon = ShownWeapon;
    }

    /// <summary>Immediately puts <paramref name="itemId"/> ready in the left hand with no draw transition (spawn or setup, #13194).</summary>
    internal void EquipOffHandImmediate(string? itemId)
    {
        hands.Equip(RustyWorlds.Actors.Hands.Left, WeaponCatalog.NormalizeOffHandId(itemId));
    }

    /// <summary>Requests <paramref name="weaponId"/> in the right hand via <see cref="HeldHands.Select"/> (waits through active contact, swaps while lowered, #13194).</summary>
    internal bool Select(string weaponId) => SelectRight(weaponId, out _);

    /// <summary>Requests <paramref name="weaponId"/> in the right hand and reports whether switching interrupted active work (#13194).</summary>
    internal bool SelectRight(string weaponId, out bool interruptedWork)
    {
        WeaponDefinition? next = WeaponCatalog.Find(weaponId);
        if (next is null)
        {
            interruptedWork = false;
            return false;
        }
        interruptedWork = hands.Select(RustyWorlds.Actors.Hands.Right, WeaponCatalog.ToHeldRightId(next.Id));
        return true;
    }

    /// <summary>Requests an off-hand utility item (or null for empty) in the left hand via <see cref="HeldHands.Select"/> (#13194).</summary>
    internal bool SelectOffHand(string? itemId) =>
        hands.Select(RustyWorlds.Actors.Hands.Left, WeaponCatalog.NormalizeOffHandId(itemId));

    /// <summary>Cycles to the next weapon in <see cref="WeaponCatalog"/> via <see cref="HeldHands.Select"/> (#13194).</summary>
    internal WeaponDefinition CycleWeapon()
    {
        WeaponDefinition next = WeaponCatalog.NextAfter(Equipped);
        SelectRight(next.Id, out _);
        return next;
    }

    /// <summary>Lowers the right hand out of view while remembering its selection; returns true if active work was interrupted (#13194).</summary>
    internal bool StowRight() => hands.Stow(RustyWorlds.Actors.Hands.Right);

    /// <summary>Raises a previously stowed right hand back into view (#13194).</summary>
    internal void DrawRight() => hands.Draw(RustyWorlds.Actors.Hands.Right);

    /// <summary>Requests a grip change on <paramref name="hand"/> without lowering the item (#13194).</summary>
    internal void ChangeGrip(Hands hand, float? seconds = null) => hands.ChangeGrip(hand, seconds);

    /// <summary>
    /// Begins a melee, firearm, or bayonet/buttstock swing once <see cref="HeldHands"/> and <see cref="Doing"/> report
    /// the required hands ready. When bound to a live <see cref="Roster"/>/<see cref="Strikes"/> and
    /// <paramref name="useStrikes"/> is true, drives the swing through <see cref="Strikes.Begin"/> so <see cref="Strikes"/>
    /// owns the player actor's <see cref="Doing"/> clock, interruption, and hit resolution (#13109 R13109-1, #13194).
    /// </summary>
    internal bool BeginSwing(
        WeaponDefinition? overrideWeapon = null,
        Vector3? aim = null,
        bool useStrikes = true,
        ActorId? targetActor = null,
        float? reachOverride = null)
    {
        EnsureStrikesBound();
        EnsurePlayerGuardAttached();
        if (Busy) return false;
        WeaponDefinition profile = overrideWeapon ?? ShownWeapon;
        bool stock = IsStockAttached?.Invoke(profile.Id) == true;
        Hands actionHands = WeaponCatalog.ActionHandsFor(profile.Id, stock);
        if (!CanActRight(actionHands)) return false;

        activeSwingWeapon = profile;
        activeSwingAim = aim is Vector3 dir && dir.LengthSquared() > 1e-6f ? Vector3.Normalize(dir) : -Vector3.UnitZ;
        activeSwingTarget = targetActor;
        activeSwingReachOverride = reachOverride;
        activeSwingIsThrow = false;
        pendingStrikePlans.Clear();
        struckActorsThisSwing = 0;
        hitAnyThisSwing = false;

        if (useStrikes && strikes is not null && playerId is ActorId pid && TryGetRosterActor(pid, out _))
        {
            if (!strikes.Begin(pid, profile.Id, activeSwingAim, at: targetActor))
            {
                activeSwingTarget = null;
                activeSwingReachOverride = null;
                return false;
            }
            playerGuard.Swings();
            strikesOwnsActiveSwing = true;
            swingCount++;
            return true;
        }

        activeSwingTarget = null;
        activeSwingReachOverride = null;
        BlowTimes times = new(
            Back: MathF.Max(0.01f, profile.WindupSeconds),
            Strike: MathF.Max(0.01f, profile.ActiveSeconds),
            Recovery: MathF.Max(0.01f, profile.RecoverySeconds));
        playerGuard.Swings();
        standaloneDoing.Begin(in times, actionHands);
        strikesOwnsActiveSwing = false;
        swingCount++;
        return true;
    }

    /// <summary>Marks that the current swing struck a target.</summary>
    internal void Landed() => hitAnyThisSwing = true;

    /// <summary>Cancels any active swing, reel, or guard (on room switch, restart, or weapon force-equip).</summary>
    internal void Reset(bool clearTrackedActors = false)
    {
        if (playerId is ActorId pid)
        {
            if (strikes is not null)
            {
                _ = strikes.LetsGo(pid);
                _ = strikes.PutsAway(pid);
                _ = strikes.Drops(pid);
            }
            if (TryGetRosterActor(pid, out Actor? playerActor)
                && playerActor.TryGet(out Doing? rosterDoing) && rosterDoing.IsUnderWay)
            {
                rosterDoing.Stops();
            }
        }
        standaloneDoing = new Doing();
        playerGuard = new Guard();
        EnsurePlayerGuardAttached();
        guardPressed = false;
        guardBreath = MaxGuardBreath;
        strikesOwnsActiveSwing = false;
        activeSwingTarget = null;
        activeSwingReachOverride = null;
        activeSwingIsThrow = false;
        struckActorsThisSwing = 0;
        pendingStrikePlans.Clear();
        pendingBlastPlans.Clear();
        hitAnyThisSwing = false;
        hands.EndWork(RustyWorlds.Actors.Hands.Right);
        hands.EndWork(RustyWorlds.Actors.Hands.Left);
        activeSwingWeapon = ShownWeapon;
        if (clearTrackedActors)
        {
            ClearTrackedActors();
        }
    }

    private void ClearTrackedActors()
    {
        creatureDoings.Clear();
        unboundActorDoings.Clear();
        foreach (Threat old in actorThreats.Values)
            playerPressure.Drops(old);
        actorThreats.Clear();
        foreach (Threat old in standaloneThreats.Values)
            playerPressure.Drops(old);
        standaloneThreats.Clear();
        pendingActorDoings.Clear();
        pendingActorUnderWay.Clear();
        pendingOriginDoings.Clear();
        pendingOriginUnderWay.Clear();
        pendingOriginThreats.Clear();
        pendingStrikesNextDeed = 0UL;
    }

    /// <summary>Returns the saved/live <see cref="ThreatState"/> tracked for stable actor <paramref name="who"/>, or null if none.</summary>
    internal ThreatState? ThreatStateOf(ActorId who)
    {
        if (who == ActorId.Nobody) return null;
        BindPendingThreatForActor(who);
        return actorThreats.TryGetValue(who, out Threat? threat) ? threat.State : null;
    }

    /// <summary>True when <paramref name="who"/> (or its <see cref="ActorOrigin"/>) still has deferred combat state waiting to bind on <see cref="Roster"/> (#13182 R13182-1).</summary>
    internal bool HasPendingRestoreFor(ActorId who)
    {
        if (who == ActorId.Nobody) return false;
        if (pendingActorDoings.ContainsKey(who) || pendingActorUnderWay.ContainsKey(who))
            return true;
        if (ledger is not null && ledger.Knows(who))
            return HasPendingRestoreFor(ledger.OriginOf(who));
        return false;
    }

    /// <summary>True when durable <paramref name="origin"/> still has deferred combat state waiting for that actor to spawn/rejoin (#13182 R13182-1).</summary>
    internal bool HasPendingRestoreFor(ActorOrigin origin) =>
        pendingOriginDoings.ContainsKey(origin)
        || pendingOriginUnderWay.ContainsKey(origin)
        || pendingOriginThreats.ContainsKey(origin);

    private bool HasAnyPendingRestore =>
        pendingActorDoings.Count > 0
        || pendingActorUnderWay.Count > 0
        || pendingOriginDoings.Count > 0
        || pendingOriginUnderWay.Count > 0
        || pendingOriginThreats.Count > 0;

    private void BindPendingThreatForActor(ActorId who)
    {
        if (who == ActorId.Nobody || pendingOriginThreats.Count == 0 || ledger is null || !ledger.Knows(who))
            return;
        ActorOrigin origin = ledger.OriginOf(who);
        if (!pendingOriginThreats.Remove(origin, out ThreatState savedThreat))
            return;
        if (ledger.FateOf(who) != Fate.Alive)
            return;
        Threat threat = ActorThreatFor(who);
        threat.State = savedThreat;
    }

    /// <summary>
    /// Applies any deferred <see cref="DoingState"/>, <see cref="UnderWayState"/>, and <see cref="ThreatState"/> for
    /// <paramref name="who"/> once it is awake on the <see cref="Roster"/>, strictly preserving the Rusty Worlds
    /// <c>Doing</c>-before-<c>Strikes</c> restore order (#13182 R13182-1/R13182-2).
    /// </summary>
    internal bool BindRestoredActor(ActorId who)
    {
        if (who == ActorId.Nobody || !HasAnyPendingRestore) return false;

        ActorOrigin? origin = ledger is not null && ledger.Knows(who) ? ledger.OriginOf(who) : null;
        if (ledger is not null && (!ledger.Knows(who) || ledger.FateOf(who) != Fate.Alive))
        {
            pendingActorDoings.Remove(who);
            pendingActorUnderWay.Remove(who);
            if (origin is not null)
            {
                pendingOriginDoings.Remove(origin);
                pendingOriginUnderWay.Remove(origin);
                pendingOriginThreats.Remove(origin);
            }
            return false;
        }

        bool applied = false;
        if (origin is not null && pendingOriginThreats.Remove(origin, out ThreatState savedThreat))
        {
            Threat threat = ActorThreatFor(who);
            threat.State = savedThreat;
            applied = true;
        }

        bool hasDoing = pendingActorDoings.ContainsKey(who) || (origin is not null && pendingOriginDoings.ContainsKey(origin));
        bool hasUnderWay = pendingActorUnderWay.ContainsKey(who) || (origin is not null && pendingOriginUnderWay.ContainsKey(origin));
        if (!hasDoing && !hasUnderWay)
            return applied;

        EnsureStrikesBound();
        Roster? liveRoster = getRoster?.Invoke();
        // Wait until the actor is genuinely Awake on Roster (not merely queued to Sleep after Actors.Call)
        // so Strikes.DropSlept never wipes restored Doing/UnderWay before the actor's first awake tick (#13182 R13182-1).
        if (liveRoster is null
            || !liveRoster.TryGet(who, out Actor? actor)
            || actor is null
            || liveRoster.PresenceOf(who) != Presence.Awake)
            return applied;

        DoingState? pendingDoing = null;
        if (origin is not null && pendingOriginDoings.Remove(origin, out DoingState originDoing))
            pendingDoing = originDoing;
        if (pendingActorDoings.Remove(who, out DoingState idDoing))
            pendingDoing ??= idDoing;

        if (pendingDoing is DoingState savedDoing)
        {
            if (!actor.TryGet(out Doing? actorDoing))
                actor.Add(actorDoing = new Doing());
            actorDoing.State = savedDoing;
            applied = true;
        }

        List<UnderWayState>? entries = null;
        if (origin is not null && pendingOriginUnderWay.Remove(origin, out List<UnderWayState>? originEntries))
        {
            entries = new List<UnderWayState>(originEntries.Count);
            for (int i = 0; i < originEntries.Count; i++)
                entries.Add(originEntries[i] with { Who = who });
        }
        if (pendingActorUnderWay.Remove(who, out List<UnderWayState>? idEntries))
        {
            entries ??= [];
            entries.AddRange(idEntries);
        }

        if (strikes is not null && entries is { Count: > 0 })
        {
            StrikesState current = strikes.Save();
            List<UnderWayState> merged = new(current.UnderWay.Count + entries.Count);
            for (int i = 0; i < current.UnderWay.Count; i++)
            {
                if (current.UnderWay[i].Who != who)
                    merged.Add(current.UnderWay[i]);
            }
            merged.AddRange(entries);
            ulong nextDeed = Math.Max(current.NextDeed, pendingStrikesNextDeed);
            _ = strikes.Restore(new StrikesState(nextDeed, merged, current.Shots), ResolveAttackForRestore);
            applied = true;
        }

        if (pendingActorUnderWay.Count == 0 && pendingOriginUnderWay.Count == 0)
            pendingStrikesNextDeed = 0UL;

        return applied;
    }

    /// <summary>Binds any deferred restored actors that have joined or woken on the live <see cref="Roster"/> (#13182 R13182-1).</summary>
    internal void BindPendingActors()
    {
        if (!HasAnyPendingRestore)
            return;
        pendingActorKeysBuffer.Clear();
        if (getRoster?.Invoke() is Roster liveRoster)
        {
            foreach (ActorId who in liveRoster.Awake)
                pendingActorKeysBuffer.Add(who);
        }
        foreach (ActorId who in pendingActorDoings.Keys)
        {
            if (!pendingActorKeysBuffer.Contains(who))
                pendingActorKeysBuffer.Add(who);
        }
        foreach (ActorId who in pendingActorUnderWay.Keys)
        {
            if (!pendingActorKeysBuffer.Contains(who))
                pendingActorKeysBuffer.Add(who);
        }
        for (int i = 0; i < pendingActorKeysBuffer.Count; i++)
            _ = BindRestoredActor(pendingActorKeysBuffer[i]);
    }

    /// <summary>
    /// Captures all active combat state (<see cref="Strikes.Save"/>, <see cref="Blasts.Save"/>, placed charges,
    /// player &amp; active roster actor <see cref="Doing.State"/>, <see cref="Guard.State"/>, and stable <see cref="ActorId"/>-keyed
    /// <see cref="Pressure"/> threats) into a <see cref="FightingSaveSnapshot"/> for <see cref="World.SaveManifest.CombatFighting"/>
    /// (#13157, #13181, #13182).
    /// </summary>
    internal FightingSaveSnapshot SaveSnapshot()
    {
        EnsureStrikesBound();
        BindPendingActors();

        StrikesState strikesState = strikes?.Save() ?? new StrikesState(1UL, [], []);
        LitState[] litCharges = blasts?.Save() ?? [];
        ulong nextPlacedOrdinal = 0UL;
        IReadOnlyList<SavedPlacedCharge> placedCharges = LiveBlastsSink is ILiveBlastSink sink
            ? sink.SavePlacedCharges(out nextPlacedOrdinal)
            : [];

        List<SavedActorDoing> actorDoings = [];
        HashSet<ActorId> savedDoingActors = [];
        if (getRoster?.Invoke() is Roster liveRoster)
        {
            foreach (ActorId who in liveRoster.Here)
            {
                if (who == playerId) continue;
                if (liveRoster.TryGet(who, out Actor? actor) && actor.TryGet(out Doing? actorDoing))
                {
                    DoingState state = actorDoing.State;
                    if (!IsDefaultDoing(in state))
                    {
                        actorDoings.Add(new SavedActorDoing(who, state));
                        savedDoingActors.Add(who);
                    }
                }
            }
        }
        foreach (KeyValuePair<ActorId, DoingState> kv in pendingActorDoings)
        {
            if (savedDoingActors.Contains(kv.Key)) continue;
            if (ledger is not null && (!ledger.Knows(kv.Key) || ledger.FateOf(kv.Key) != Fate.Alive)) continue;
            DoingState pendingState = kv.Value;
            if (!IsDefaultDoing(in pendingState))
            {
                actorDoings.Add(new SavedActorDoing(kv.Key, pendingState));
                savedDoingActors.Add(kv.Key);
            }
        }

        PressureState? strikesPressure = strikes is not null && playerId is ActorId pid
            ? strikes.KeepsPressure(pid)
            : null;

        List<ThreatOf> savedThreats = new(actorThreats.Count);
        foreach (KeyValuePair<ActorId, Threat> kv in actorThreats)
        {
            if (kv.Key == ActorId.Nobody) continue;
            if (ledger is not null && (!ledger.Knows(kv.Key) || ledger.FateOf(kv.Key) != Fate.Alive)) continue;
            savedThreats.Add(new ThreatOf(kv.Key, kv.Value.State));
        }

        List<UnderWayState> combinedUnderWay = [.. strikesState.UnderWay];
        if (pendingActorUnderWay.Count > 0)
        {
            HashSet<ActorId> liveUnderWayActors = [.. strikesState.UnderWay.Select(static u => u.Who)];
            foreach (KeyValuePair<ActorId, List<UnderWayState>> kv in pendingActorUnderWay)
            {
                if (liveUnderWayActors.Contains(kv.Key)) continue;
                if (ledger is not null && (!ledger.Knows(kv.Key) || ledger.FateOf(kv.Key) != Fate.Alive)) continue;
                combinedUnderWay.AddRange(kv.Value);
            }
        }

        List<SavedActorOrigin> actorOrigins = CollectActorOrigins(
            new StrikesState(strikesState.NextDeed, combinedUnderWay, strikesState.Shots),
            litCharges,
            actorDoings,
            savedThreats,
            strikesPressure,
            activeSwingTarget);

        // Preserve any still-pending origin-keyed records if saving again before those actors rejoin the Roster.
        if (pendingOriginDoings.Count > 0 || pendingOriginUnderWay.Count > 0 || pendingOriginThreats.Count > 0)
        {
            ulong nextPlaceholder = 1_000_000UL;
            for (int i = 0; i < actorOrigins.Count; i++)
                nextPlaceholder = Math.Max(nextPlaceholder, actorOrigins[i].Who.Value + 1UL);
            Dictionary<ActorOrigin, ActorId> placeholderIds = [];
            foreach (ActorOrigin origin in pendingOriginDoings.Keys
                .Concat(pendingOriginUnderWay.Keys)
                .Concat(pendingOriginThreats.Keys))
            {
                if (!placeholderIds.ContainsKey(origin))
                {
                    ActorId assigned = new(nextPlaceholder++);
                    placeholderIds[origin] = assigned;
                    actorOrigins.Add(new SavedActorOrigin(assigned, origin));
                }
            }
            foreach (KeyValuePair<ActorOrigin, DoingState> kv in pendingOriginDoings)
            {
                DoingState pendingState = kv.Value;
                if (!IsDefaultDoing(in pendingState))
                    actorDoings.Add(new SavedActorDoing(placeholderIds[kv.Key], pendingState));
            }
            foreach (KeyValuePair<ActorOrigin, List<UnderWayState>> kv in pendingOriginUnderWay)
            {
                ActorId assigned = placeholderIds[kv.Key];
                for (int i = 0; i < kv.Value.Count; i++)
                    combinedUnderWay.Add(kv.Value[i] with { Who = assigned });
            }
            foreach (KeyValuePair<ActorOrigin, ThreatState> kv in pendingOriginThreats)
                savedThreats.Add(new ThreatOf(placeholderIds[kv.Key], kv.Value));
        }

        strikesState = new StrikesState(
            Math.Max(strikesState.NextDeed, pendingStrikesNextDeed),
            combinedUnderWay,
            strikesState.Shots);
        actorDoings.Sort(static (a, b) => a.Who.Value.CompareTo(b.Who.Value));
        savedThreats.Sort(static (a, b) => a.Who.Value.CompareTo(b.Who.Value));
        actorOrigins.Sort(static (a, b) => a.Who.Value.CompareTo(b.Who.Value));

        return new FightingSaveSnapshot(
            Strikes: strikesState,
            LitCharges: litCharges,
            PlacedCharges: placedCharges,
            NextPlacedChargeOrdinal: nextPlacedOrdinal,
            PlayerDoing: ActivePlayerDoing.State,
            PlayerGuard: playerGuard.State,
            GuardBreath: Math.Clamp(guardBreath, 0f, MaxGuardBreath),
            ActiveSwingWeaponId: activeSwingWeapon.Id,
            ActiveSwingAim: activeSwingAim,
            ActiveSwingIsThrow: activeSwingIsThrow,
            ActiveThrowSpeed: activeThrowSpeed,
            StrikesOwnsActiveSwing: strikesOwnsActiveSwing,
            ActiveSwingTarget: activeSwingTarget,
            ActiveSwingReachOverride: activeSwingReachOverride,
            SwingCount: Math.Max(0, swingCount),
            HitAnyThisSwing: hitAnyThisSwing,
            ActorDoings: actorDoings,
            StrikesPlayerPressure: strikesPressure,
            PlayerPressureLeft: MathF.Max(0f, playerPressure.Left),
            ActorThreats: savedThreats,
            ActorOrigins: actorOrigins,
            PlayerHands: hands.State);
    }

    private List<SavedActorOrigin> CollectActorOrigins(
        StrikesState strikesState,
        IReadOnlyList<LitState> litCharges,
        IReadOnlyList<SavedActorDoing> actorDoings,
        IReadOnlyList<ThreatOf> savedThreats,
        PressureState? strikesPressure,
        ActorId? swingTarget)
    {
        if (ledger is null) return [];
        HashSet<ActorId> ids = [];
        void AddIfKnown(ActorId? maybeId)
        {
            if (maybeId is ActorId id && id != ActorId.Nobody && ledger.Knows(id))
                ids.Add(id);
        }

        AddIfKnown(swingTarget);
        for (int i = 0; i < actorDoings.Count; i++) AddIfKnown(actorDoings[i].Who);
        for (int i = 0; i < savedThreats.Count; i++) AddIfKnown(savedThreats[i].Who);
        if (strikesPressure is PressureState sp)
        {
            for (int i = 0; i < sp.Threats.Count; i++) AddIfKnown(sp.Threats[i].Who);
        }
        for (int i = 0; i < litCharges.Count; i++)
        {
            AddIfKnown(litCharges[i].By);
            AddIfKnown(litCharges[i].Holder);
        }
        for (int i = 0; i < strikesState.UnderWay.Count; i++)
        {
            UnderWayState u = strikesState.UnderWay[i];
            AddIfKnown(u.Who);
            AddIfKnown(u.At);
            if (u.Struck is not null)
                for (int j = 0; j < u.Struck.Count; j++) AddIfKnown(u.Struck[j]);
            AddIfKnown(u.Making?.At);
            AddIfKnown(u.Ready?.At);
            if (u.Up is UpheldState up)
            {
                AddIfKnown(up.At);
                for (int j = 0; j < up.Met.Count; j++) AddIfKnown(up.Met[j].Who);
                for (int j = 0; j < up.Spared.Count; j++) AddIfKnown(up.Spared[j]);
            }
            if (u.Lunge?.Waiting is IReadOnlyList<ActorId> waiting)
                for (int j = 0; j < waiting.Count; j++) AddIfKnown(waiting[j]);
        }
        for (int i = 0; i < strikesState.Shots.Count; i++)
        {
            AddIfKnown(strikesState.Shots[i].By);
            AddIfKnown(strikesState.Shots[i].Whom);
        }

        List<SavedActorOrigin> origins = new(ids.Count);
        foreach (ActorId id in ids)
            origins.Add(new SavedActorOrigin(id, ledger.OriginOf(id)));
        origins.Sort(static (a, b) => a.Who.Value.CompareTo(b.Who.Value));
        return origins;
    }

    /// <summary>
    /// Restores active combat state in the documented Rusty Worlds <c>v0.1.107-dev</c>/<c>v0.1.108-dev</c> order:
    /// actor <see cref="Doing.State"/> &amp; <see cref="Guard.State"/> -&gt; actor-aware <see cref="Strikes.Restore(StrikesState, Func{ActorId, string, Attack?})"/>
    /// -&gt; <see cref="Pressure"/> / <see cref="Strikes.Restores"/> -&gt; placed charges &amp; <see cref="Blasts.Restore"/>.
    /// Living actors not yet present/awake on the <see cref="Roster"/> (such as overworld foes during a fresh world load)
    /// have their <see cref="DoingState"/> and <see cref="UnderWayState"/> deferred by stable <see cref="ActorId"/> until
    /// they rejoin and wake, strictly preserving <c>Doing</c>-before-<c>Strikes</c> order (#13157, #13181, #13182 R13182-1/R13182-2).
    /// When <paramref name="playerKeysReleased"/> is true, releases held cast/heavy-blow/guard keys cleanly via
    /// <see cref="Strikes.LetsGo"/>, <see cref="Strikes.PutsAway"/>, <see cref="Strikes.Drops"/>, and <see cref="Guard.Release"/>
    /// without cancelling ordinary swings or recovery.
    /// </summary>
    internal FightingRestoreReceipt RestoreSnapshot(
        FightingSaveSnapshot saved,
        bool playerKeysReleased = true,
        Func<string, bool>? hasItem = null)
    {
        ArgumentNullException.ThrowIfNull(saved);
        EnsureStrikesBound();
        EnsurePlayerGuardAttached();

        pendingStrikePlans.Clear();
        pendingBlastPlans.Clear();
        struckActorsThisSwing = 0;
        pendingActorDoings.Clear();
        pendingActorUnderWay.Clear();
        pendingOriginDoings.Clear();
        pendingOriginUnderWay.Clear();
        pendingOriginThreats.Clear();
        pendingStrikesNextDeed = 0UL;
        creatureDoings.Clear();

        // Map saved ActorIds -> saved ActorOrigins, and match against actors ALREADY present on the live Ledger/Roster
        // without calling Ledger.Know() on unregistered overworld herds (#13182 R13182-1/R13182-2).
        Dictionary<ActorId, ActorOrigin> savedOrigins = [];
        for (int i = 0; i < saved.ActorOrigins.Count; i++)
            savedOrigins[saved.ActorOrigins[i].Who] = saved.ActorOrigins[i].Origin;
        Dictionary<ActorId, ActorId> idMap = BuildExistingActorIdMap(saved.ActorOrigins);
        ActorId MapId(ActorId raw) => idMap.TryGetValue(raw, out ActorId mapped) ? mapped : raw;
        ActorId? MapNullableId(ActorId? raw) => raw is ActorId id ? MapId(id) : null;

        bool IsKnownDead(ActorId rawId, out ActorId liveId, out ActorOrigin? origin)
        {
            savedOrigins.TryGetValue(rawId, out origin);
            if (idMap.TryGetValue(rawId, out liveId))
                return ledger is not null && (!ledger.Knows(liveId) || ledger.FateOf(liveId) != Fate.Alive);
            liveId = rawId;
            if (origin is not null && origin.Kind != OriginKind.Made)
                return false; // Persistent world/herd origin not yet registered in Ledger — alive until proven dead on spawn.
            return ledger is not null && (!ledger.Knows(rawId) || ledger.FateOf(rawId) != Fate.Alive);
        }

        activeSwingWeapon = ResolveWeaponOrNull(saved.ActiveSwingWeaponId) ?? ShownWeapon;
        activeSwingAim = saved.ActiveSwingAim.LengthSquared() > 1e-6f
            ? Vector3.Normalize(saved.ActiveSwingAim)
            : -Vector3.UnitZ;
        activeSwingIsThrow = saved.ActiveSwingIsThrow;
        activeThrowSpeed = saved.ActiveThrowSpeed > 0f ? saved.ActiveThrowSpeed : 11.5f;
        activeSwingTarget = MapNullableId(saved.ActiveSwingTarget);
        activeSwingReachOverride = saved.ActiveSwingReachOverride;
        swingCount = Math.Max(0, saved.SwingCount);
        hitAnyThisSwing = saved.HitAnyThisSwing;
        guardBreath = Math.Clamp(saved.GuardBreath, 0f, MaxGuardBreath);
        playerGuard.State = saved.PlayerGuard;
        guardPressed = !playerKeysReleased && saved.PlayerGuard.Held;

        // 1. Restore actor Doing states BEFORE Strikes.Restore (v0.1.107-dev contract).
        // Attach playerGuard onto the live player Doing BEFORE setting Doing.State so guard state synchronizes cleanly.
        bool playerHasStandaloneBlow = !saved.StrikesOwnsActiveSwing
            && (saved.PlayerDoing.Blow.HasValue || saved.PlayerDoing.Left.HasValue || saved.PlayerDoing.None.HasValue);
        if (playerId is ActorId pid && TryGetRosterActor(pid, out Actor? playerActor))
        {
            if (!playerActor.TryGet(out Doing? rosterDoing))
                playerActor.Add(rosterDoing = new Doing());
            rosterDoing.Guard = playerGuard;
            rosterDoing.GuardTakes = RustyWorlds.Actors.Hands.Right;
            standaloneDoing.Guard = null;
            if (playerHasStandaloneBlow)
            {
                standaloneDoing.State = saved.PlayerDoing;
                rosterDoing.State = new DoingState();
            }
            else
            {
                standaloneDoing = new Doing();
                rosterDoing.State = saved.PlayerDoing;
            }
        }
        else
        {
            standaloneDoing.Guard = playerGuard;
            standaloneDoing.GuardTakes = RustyWorlds.Actors.Hands.Right;
            standaloneDoing.State = saved.PlayerDoing;
        }

        Roster? liveRosterNow = getRoster?.Invoke();
        for (int i = 0; i < saved.ActorDoings.Count; i++)
        {
            SavedActorDoing entry = saved.ActorDoings[i];
            if (entry.Who == ActorId.Nobody) continue;
            if (IsKnownDead(entry.Who, out ActorId liveWho, out ActorOrigin? origin)) continue;
            if (liveWho == playerId) continue;

            if (liveRosterNow is not null
                && liveRosterNow.TryGet(liveWho, out Actor? actor)
                && liveRosterNow.PresenceOf(liveWho) == Presence.Awake)
            {
                if (!actor.TryGet(out Doing? actorDoing))
                    actor.Add(actorDoing = new Doing());
                actorDoing.State = entry.Doing;
            }
            else if (origin is not null && origin.Kind != OriginKind.Made)
            {
                pendingOriginDoings[origin] = entry.Doing;
            }
            else if (ledger is null || (ledger.Knows(liveWho) && ledger.FateOf(liveWho) == Fate.Alive))
            {
                pendingActorDoings[liveWho] = entry.Doing;
            }
        }

        // 2. Restore Strikes via actor-aware overload.
        // Living actors not yet awake on the Roster defer resolvable UnderWay entries by ActorOrigin until wake
        // (preserving Doing-before-Strikes order), while unknown attacks or dead/unknown actors still pass through to report drops.
        IReadOnlyList<string> droppedAttacks = [];
        if (strikes is not null)
        {
            List<UnderWayState> immediateUnderWay = new(saved.Strikes.UnderWay.Count);
            for (int i = 0; i < saved.Strikes.UnderWay.Count; i++)
            {
                UnderWayState rawOne = saved.Strikes.UnderWay[i];
                bool dead = IsKnownDead(rawOne.Who, out ActorId liveWho, out ActorOrigin? origin);
                UnderWayState one = RemapUnderWay(rawOne, MapId, MapNullableId);
                bool awakeNow = liveRosterNow is not null
                    && liveRosterNow.TryGet(one.Who, out _)
                    && liveRosterNow.PresenceOf(one.Who) == Presence.Awake;
                bool deferByOrigin = !awakeNow
                    && !dead
                    && one.Who != playerId
                    && origin is not null
                    && origin.Kind != OriginKind.Made
                    && CanResolveUnderWayAttacks(one);
                bool deferById = !awakeNow
                    && !dead
                    && !deferByOrigin
                    && one.Who != playerId
                    && ledger is not null
                    && ledger.Knows(one.Who)
                    && ledger.FateOf(one.Who) == Fate.Alive
                    && CanResolveUnderWayAttacks(one);
                if (deferByOrigin)
                {
                    if (!pendingOriginUnderWay.TryGetValue(origin!, out List<UnderWayState>? list))
                        pendingOriginUnderWay[origin!] = list = [];
                    list.Add(one);
                    pendingStrikesNextDeed = Math.Max(pendingStrikesNextDeed, saved.Strikes.NextDeed);
                    continue;
                }
                if (deferById)
                {
                    if (!pendingActorUnderWay.TryGetValue(one.Who, out List<UnderWayState>? list))
                        pendingActorUnderWay[one.Who] = list = [];
                    list.Add(one);
                    pendingStrikesNextDeed = Math.Max(pendingStrikesNextDeed, saved.Strikes.NextDeed);
                    continue;
                }
                immediateUnderWay.Add(one);
            }

            List<ShotState> remappedShots = new(saved.Strikes.Shots.Count);
            for (int i = 0; i < saved.Strikes.Shots.Count; i++)
            {
                ShotState s = saved.Strikes.Shots[i];
                remappedShots.Add(s with { By = MapId(s.By), Whom = MapNullableId(s.Whom) });
            }

            StrikesState immediateStrikes = new(saved.Strikes.NextDeed, immediateUnderWay, remappedShots);
            droppedAttacks = strikes.Restore(immediateStrikes, ResolveAttackForRestore);
        }

        // 3. Restore Pressure by durable ActorOrigin / stable ActorId (never session-local spawn numbers, #13182 R13182-2).
        playerPressure.Left = MathF.Max(0f, saved.PlayerPressureLeft);
        foreach (Threat oldThreat in actorThreats.Values)
            playerPressure.Drops(oldThreat);
        actorThreats.Clear();
        foreach (Threat oldThreat in standaloneThreats.Values)
            playerPressure.Drops(oldThreat);
        standaloneThreats.Clear();
        for (int i = 0; i < saved.ActorThreats.Count; i++)
        {
            ThreatOf entry = saved.ActorThreats[i];
            if (entry.Who == ActorId.Nobody) continue;
            if (IsKnownDead(entry.Who, out ActorId liveWho, out ActorOrigin? origin)) continue;

            if (liveRosterNow is not null && liveRosterNow.TryGet(liveWho, out _))
            {
                Threat threat = playerPressure.Adds();
                threat.State = entry.State;
                actorThreats[liveWho] = threat;
            }
            else if (origin is not null && origin.Kind != OriginKind.Made)
            {
                pendingOriginThreats[origin] = entry.State;
            }
            else if (ledger is null || (ledger.Knows(liveWho) && ledger.FateOf(liveWho) == Fate.Alive))
            {
                Threat threat = playerPressure.Adds();
                threat.State = entry.State;
                actorThreats[liveWho] = threat;
            }
        }
        if (strikes is not null && saved.StrikesPlayerPressure is PressureState sp && playerId is ActorId pressurePid)
        {
            List<ThreatOf> remappedThreats = [.. sp.Threats.Select(t => new ThreatOf(MapId(t.Who), t.State))];
            strikes.Restores(pressurePid, new PressureState(sp.Left, remappedThreats));
        }

        // 4. Restore placed powder charges (so LitState.Thing references resolve) and burning Blasts fuses.
        LiveBlastsSink?.RestorePlacedCharges(saved.PlacedCharges, saved.NextPlacedChargeOrdinal);
        List<LitState> remappedLit = new(saved.LitCharges.Count);
        for (int i = 0; i < saved.LitCharges.Count; i++)
        {
            LitState lit = saved.LitCharges[i];
            remappedLit.Add(lit with { By = MapNullableId(lit.By), Holder = MapNullableId(lit.Holder) });
        }
        IReadOnlyList<string> droppedCharges = blasts is not null && LiveBlastsSink is ILiveBlastSink sink
            ? blasts.Restore(remappedLit, sink.ResolveCharge)
            : [];

        // 4b. Restore HeldHands strictly AFTER Ledger -> Roster -> Doing/Guard -> Strikes.Restore (docs/holding.md, #13194).
        IReadOnlyList<string> droppedHeld = [];
        if (saved.PlayerHands is HeldHandsState savedHands)
        {
            droppedHeld = hands.Restore(savedHands, hasItem);
        }

        // 5. Post-restore key-release safety (v0.1.107-dev / v0.1.108-dev): when the player is no longer holding
        // input keys on load, end any kept-up cast, put away any held/making-ready cast, drop any held-back drawn
        // blow (leaving ordinary committed/tap swings and recovery untouched), and release guard.
        if (playerKeysReleased)
        {
            if (strikes is not null && playerId is ActorId releasePid
                && TryGetRosterActor(releasePid, out Actor? releasePlayer)
                && releasePlayer.TryGet(out Doing? releaseDoing))
            {
                ReleaseHeldLane(strikes, releasePid, releaseDoing, RustyWorlds.Actors.Hands.Right);
                ReleaseHeldLane(strikes, releasePid, releaseDoing, RustyWorlds.Actors.Hands.Left);
                ReleaseHeldLane(strikes, releasePid, releaseDoing, RustyWorlds.Actors.Hands.None);
            }
            guardPressed = false;
            playerGuard.Release();
        }

        // 6. Reconcile Strikes swing ownership with actual post-restore Doing state.
        bool rosterStillActing = saved.StrikesOwnsActiveSwing
            && playerId is ActorId ownPid
            && TryGetRosterActor(ownPid, out Actor? livePlayer)
            && livePlayer.TryGet(out Doing? liveDoing)
            && liveDoing.Is is DoingIs.Warning or DoingIs.Committed or DoingIs.Strike or DoingIs.Recovery or DoingIs.Keeping;
        strikesOwnsActiveSwing = rosterStillActing;
        if (!rosterStillActing)
        {
            activeSwingIsThrow = false;
            activeSwingTarget = null;
            activeSwingReachOverride = null;
        }

        return new FightingRestoreReceipt(true, droppedAttacks, droppedCharges, droppedHeld);
    }

    private Dictionary<ActorId, ActorId> BuildExistingActorIdMap(IReadOnlyList<SavedActorOrigin> savedOrigins)
    {
        Dictionary<ActorId, ActorId> map = [];
        if (ledger is null || savedOrigins.Count == 0) return map;

        // Build lookup over actors already present on Roster (and exact-ID matches already restored into Ledger)
        // WITHOUT calling Ledger.Know() on unregistered overworld herds!
        Dictionary<ActorOrigin, ActorId> liveByOrigin = [];
        if (getRoster?.Invoke() is Roster liveRoster)
        {
            foreach (ActorId who in liveRoster.Here)
            {
                if (ledger.Knows(who))
                    liveByOrigin[ledger.OriginOf(who)] = who;
            }
        }
        if (playerId is ActorId pid && ledger.Knows(pid))
            liveByOrigin[ledger.OriginOf(pid)] = pid;

        for (int i = 0; i < savedOrigins.Count; i++)
        {
            (ActorId savedId, ActorOrigin origin) = savedOrigins[i];
            if (savedId == ActorId.Nobody) continue;
            if (liveByOrigin.TryGetValue(origin, out ActorId liveMatch))
            {
                map[savedId] = liveMatch;
            }
            else if (ledger.Knows(savedId) && ledger.OriginOf(savedId) == origin)
            {
                map[savedId] = savedId;
            }
        }
        return map;
    }

    private static UnderWayState RemapUnderWay(UnderWayState one, Func<ActorId, ActorId> mapId, Func<ActorId?, ActorId?> mapNullable) =>
        one with
        {
            Who = mapId(one.Who),
            At = mapNullable(one.At),
            Struck = one.Struck is { Count: > 0 } ? [.. one.Struck.Select(mapId)] : one.Struck,
            Making = one.Making is HeldState mk ? mk with { At = mapNullable(mk.At) } : null,
            Ready = one.Ready is HeldState rd ? rd with { At = mapNullable(rd.At) } : null,
            Up = one.Up is UpheldState up
                ? up with
                {
                    At = mapNullable(up.At),
                    Met = [.. up.Met.Select(m => new UpheldMet(mapId(m.Who), m.Lost))],
                    Spared = [.. up.Spared.Select(mapId)],
                }
                : null,
            Lunge = one.Lunge is LungeState lg
                ? lg with { Waiting = lg.Waiting is { Count: > 0 } ? [.. lg.Waiting.Select(mapId)] : lg.Waiting }
                : null,
        };

    private bool CanResolveUnderWayAttacks(UnderWayState one)
    {
        if (one.Attack is string attackName && ResolveAttackForRestore(one.Who, attackName) is null)
            return false;
        if (one.Making is HeldState mk && ResolveAttackForRestore(one.Who, mk.Attack) is null)
            return false;
        if (one.Ready is HeldState rd && ResolveAttackForRestore(one.Who, rd.Attack) is null)
            return false;
        return true;
    }

    /// <summary>Drops any in-flight <see cref="Strikes"/> shots belonging to closing separate spaces while keeping overworld fights intact.</summary>
    internal void ClearSeparateSpaceShots(string overworldPlace)
    {
        if (strikes is null) return;
        StrikesState current = strikes.Save();
        if (current.Shots.Count == 0) return;
        List<ShotState> kept = [.. current.Shots.Where(s => string.Equals(s.Place, overworldPlace, StringComparison.Ordinal))];
        if (kept.Count == current.Shots.Count) return;
        strikes.Restore(current with { Shots = kept }, ResolveAttackForRestore);
    }

    private static void ReleaseHeldLane(Strikes liveStrikes, ActorId who, Doing doing, Hands lane)
    {
        HandState state = doing.Of(lane);
        if (state.Is == DoingIs.Keeping || state.Attack?.Cast?.Keeps is not null)
            _ = liveStrikes.LetsGo(who, hand: lane);
        if (state.Ready is not null || (state.Attack?.Cast is not null && state.Is is DoingIs.Warning or DoingIs.Committed))
            _ = liveStrikes.PutsAway(who, hand: lane);
        if (state.IsHeld)
            _ = liveStrikes.Drops(who, hand: lane);
    }

    private static bool IsDefaultDoing(in DoingState state) =>
        state.Is == DoingIs.Free
        && state.Into == 0f
        && state.Lasts == 0f
        && !state.IsOpen
        && state.Push == Vector3.Zero
        && state.PushLasts == 0f
        && state.Goes == Vector3.Zero
        && state.SinceFlinch >= DefaultSinceFlinch
        && state.Count == 0u
        && state.Rise == 0f
        && state.Longer == 0f
        && !state.Blow.HasValue
        && !state.Left.HasValue
        && !state.None.HasValue;

    /// <summary>
    /// Advances player <see cref="Doing"/>, <see cref="Guard"/>, <see cref="Pressure"/>, tracked creature
    /// <see cref="Doing"/> states, <see cref="Strikes"/>, and <see cref="StrikeLog"/> by <paramref name="deltaSeconds"/>.
    /// </summary>
    internal FightingStepOutcome Step(
        float deltaSeconds,
        bool wantsGuard = false,
        bool guardForbidden = false,
        int equippedGuardBonus = 0,
        Vector3? aim = null,
        bool playerDown = false)
    {
        lastEquippedGuardBonus = equippedGuardBonus;
        if (deltaSeconds <= 0f)
            return new FightingStepOutcome(false, false, Vector3.Zero, false, false, default);

        EnsureStrikesBound();
        BindPendingActors();
        EnsurePlayerGuardAttached();
        if (!activeSwingTarget.HasValue && aim is Vector3 liveAim && liveAim.LengthSquared() > 1e-6f)
            activeSwingAim = Vector3.Normalize(liveAim);

        playerPressure.Step(deltaSeconds);

        // 0. Step HeldHands BEFORE Guard and Strikes.Step so active Doing phases bound lowering
        //    and work availability identically in short and long steps (docs/holding.md, #13194).
        Doing doingBefore = ActivePlayerDoing;
        Doing handsDoing = playerDown && doingBefore.Of(RustyWorlds.Actors.Hands.Right).Is != DoingIs.Down
            ? DownDoing
            : doingBefore;
        HeldStep heldStep = hands.Step(deltaSeconds, handsDoing);

        // 1. Update player Guard edges & step Guard via Doing.Guards so Doing.Of(Right).Is reflects DoingIs.Guard.
        bool want = wantsGuard && !guardForbidden && !playerDown;
        if (want && !guardPressed)
        {
            guardPressed = true;
            playerGuard.Press();
        }
        else if (!want && guardPressed)
        {
            guardPressed = false;
            playerGuard.Release();
        }

        GuardNow guardNow = BuildPlayerGuardNow(guardForbidden || playerDown, equippedGuardBonus);
        Doing guardOwner = ActivePlayerDoing;
        bool wasUnderWayBeforeGuard = guardOwner.IsUnderWay && guardOwner.Is != DoingIs.Strike;
        GuardStep guardStep = guardOwner.Guard is not null
            ? guardOwner.Guards(deltaSeconds, in guardNow)
            : playerGuard.Step(deltaSeconds, in guardNow);
        if (guardStep.Spends > 0f)
            guardBreath = MathF.Max(0f, guardBreath - guardStep.Spends);
        else
            guardBreath = MathF.Min(MaxGuardBreath, guardBreath + (GuardBreathRegenPerSecond * deltaSeconds));

        if (guardStep.Rose && wasUnderWayBeforeGuard)
        {
            // Guarding during early windup or recovery cleanly breaks off the swing.
            if (guardOwner.IsUnderWay && guardOwner.Is != DoingIs.Strike)
                guardOwner.Stops();
            strikesOwnsActiveSwing = false;
            activeSwingTarget = null;
            activeSwingReachOverride = null;
            activeSwingIsThrow = false;
            pendingStrikePlans.Clear();
            hitAnyThisSwing = false;
        }

        // 2. Advance live Strikes (single clock for roster actors AND StrikeLog, R13109-1 & R13109-3) and collect player Doing.Goes() shove (#13193).
        Vector3 playerShove = Vector3.Zero;
        DoingIs beforePhase = ActivePlayerDoing.Is;
        bool wasStrikesOwned = strikesOwnsActiveSwing;
        if (strikes is not null)
        {
            if (TryGetPlayerRosterDoing(out Doing rosterBeforeStep))
                playerShove += rosterBeforeStep.Goes();
            if (strikesOwnsActiveSwing && playerId is ActorId pid && !activeSwingTarget.HasValue)
                strikes.Aim(pid, activeSwingAim);
            strikes.Step(deltaSeconds);
            if (TryGetPlayerRosterDoing(out Doing rosterAfterStep))
                playerShove += rosterAfterStep.Goes();
        }
        else
        {
            log.Step(deltaSeconds);
            // When bound to a Roster without Barriers/Strikes (e.g. headless Creatures Arena), advance awake
            // roster actors' Doing states so staggers, flinches, and pushes expire cleanly on time and forward player shoves.
            if (getBarriers is null && getRoster?.Invoke() is Roster rosterWithoutStrikes)
            {
                foreach (ActorId who in rosterWithoutStrikes.Awake)
                {
                    if (!rosterWithoutStrikes.TryGet(who, out Actor? actor) || !actor.TryGet(out Doing? actorDoing))
                        continue;
                    Vector3 actorShove = StepStandaloneDoing(actorDoing, deltaSeconds);
                    if (who == playerId)
                        playerShove += actorShove;
                }
            }
            else if (TryGetPlayerRosterDoing(out Doing pendingRosterPlayerDoing))
            {
                playerShove += pendingRosterPlayerDoing.Goes();
            }
        }

        bool activeWindow = false;
        bool hitPeak = false;

        if (wasStrikesOwned)
        {
            Doing rosterDoing = ActivePlayerDoing;
            DoingIs afterPhase = rosterDoing.Is;
            bool enteredStrike = beforePhase is DoingIs.Warning or DoingIs.Committed
                && afterPhase is DoingIs.Strike or DoingIs.Recovery or DoingIs.Free;
            activeWindow = afterPhase == DoingIs.Strike || enteredStrike;
            hitPeak = enteredStrike;
            if (afterPhase is DoingIs.Free or DoingIs.Guard or DoingIs.Down)
            {
                strikesOwnsActiveSwing = false;
                activeSwingTarget = null;
                activeSwingReachOverride = null;
                activeSwingIsThrow = false;
                pendingStrikePlans.Clear();
            }

            // Finish draining any push that landed on standaloneDoing while firing right before a roster swing.
            playerShove += StepStandaloneDoing(standaloneDoing, deltaSeconds);
        }
        else
        {
            // Standalone cadence (firearm recoil/shot cooldown or unbound unit tests).
            playerShove += standaloneDoing.Goes();
            activeWindow = standaloneDoing.Is == DoingIs.Strike;
            float left = deltaSeconds;
            for (int iter = 0; iter < 8 && (left > 0f || (standaloneDoing.Is == DoingIs.Committed && standaloneDoing.Until <= 0f)); iter++)
            {
                float prevLeft = left;
                DoingStep step = standaloneDoing.Step(left);
                playerShove += standaloneDoing.Goes();
                if (standaloneDoing.Is == DoingIs.Strike)
                    activeWindow = true;
                if (step.Hits)
                {
                    activeWindow = true;
                    hitPeak = true;
                }
                left = step.Left;
                if (left <= 0f && !(standaloneDoing.Is == DoingIs.Committed && standaloneDoing.Until <= 0f))
                    break;
                if (!step.Commits && !step.Hits && !step.Ends && left >= prevLeft - 1e-6f && left > 0f)
                    break;
            }
        }

        // 3. Step standalone / unbound-actor Doing states (unbound mode only; roster actors are stepped above or by Strikes).
        if (unboundActorDoings.Count > 0)
        {
            foreach (Doing actorDoing in unboundActorDoings.Values)
                _ = StepStandaloneDoing(actorDoing, deltaSeconds);
        }
        if (creatureDoings.Count > 0)
        {
            foreach (Doing creatureDoing in creatureDoings.Values)
                _ = StepStandaloneDoing(creatureDoing, deltaSeconds);
        }

        return new FightingStepOutcome(
            activeWindow,
            hitPeak,
            Vector3.Zero,
            guardStep.Rose,
            guardStep.Broke,
            heldStep,
            ActiveWindowWeapon: activeWindow ? activeSwingWeapon : null,
            ActiveWindowStrikesOwned: activeWindow && wasStrikesOwned,
            PlayerShove: playerShove);
    }

    private static Vector3 StepStandaloneDoing(Doing doing, float deltaSeconds)
    {
        Vector3 shove = doing.Goes();
        if (doing.Is == DoingIs.Free && !doing.IsPushed) return shove;
        float left = deltaSeconds;
        for (int iter = 0; iter < 8 && (left > 0f || (doing.Is == DoingIs.Committed && doing.Until <= 0f)); iter++)
        {
            float prevLeft = left;
            DoingStep step = doing.Step(left);
            shove += doing.Goes();
            left = step.Left;
            if (left <= 0f && !(doing.Is == DoingIs.Committed && doing.Until <= 0f)) break;
            if (!step.Commits && !step.Hits && !step.Ends && left >= prevLeft - 1e-6f && left > 0f) break;
        }
        return shove;
    }

    /// <summary>Returns the tracked <see cref="Doing"/> state for <paramref name="creatureId"/>.</summary>
    internal Doing CreatureDoingFor(int creatureId)
    {
        if (!creatureDoings.TryGetValue(creatureId, out Doing? doing))
        {
            doing = new Doing();
            creatureDoings[creatureId] = doing;
        }
        return doing;
    }

    /// <summary>True while <paramref name="creatureId"/> (or its stable <paramref name="actorId"/>) is staggered or open from a heavy hit or parry.</summary>
    internal bool IsCreatureStaggered(int creatureId, ActorId? actorId = null)
    {
        if (actorId is ActorId who && who != ActorId.Nobody)
        {
            _ = BindRestoredActor(who);
            if (TryGetRosterActor(who, out Actor? actor) && actor.TryGet(out Doing? rosterDoing))
                return rosterDoing.Is == DoingIs.Stagger || rosterDoing.IsOpen;
            if (getRoster is null && unboundActorDoings.TryGetValue(who, out Doing? unboundDoing))
                return unboundDoing.Is == DoingIs.Stagger || unboundDoing.IsOpen;
            if (pendingActorDoings.TryGetValue(who, out DoingState pending))
                return pending.Is == DoingIs.Stagger || pending.IsOpen;
            if (ledger is not null && ledger.Knows(who)
                && pendingOriginDoings.TryGetValue(ledger.OriginOf(who), out DoingState originPending))
                return originPending.Is == DoingIs.Stagger || originPending.IsOpen;
            return false;
        }
        return creatureDoings.TryGetValue(creatureId, out Doing? doing) && (doing.Is == DoingIs.Stagger || doing.IsOpen);
    }

    /// <summary>Updates shared <see cref="Pressure"/> sight awareness for a pursuing creature (keyed by stable <see cref="ActorId"/> when live).</summary>
    internal void NoticeThreat(int creatureId, Vector3 playerFeetWorld, Vector3 playerForward, Vector3 creatureFeetWorld, bool clearSight, ActorId? actorId = null)
    {
        if (actorId is ActorId boundWho && boundWho != ActorId.Nobody)
            BindPendingThreatForActor(boundWho);
        Threat threat = actorId is ActorId who && who != ActorId.Nobody
            ? ActorThreatFor(who)
            : StandaloneThreatFor(creatureId);
        if (clearSight && !Pressure.Unseen(playerFeetWorld, playerForward, creatureFeetWorld))
            threat.Noticed();
    }

    /// <summary>
    /// Asks shared <see cref="Pressure"/> whether <paramref name="creatureId"/> / <paramref name="actorId"/> has a turn to strike the player now.
    /// Keeps solo/pair encounters responsive while preventing simultaneous multi-creature dogpiles.
    /// </summary>
    internal bool HasCreatureTurn(int creatureId, float hitsInSeconds, int activeOtherStrikes, float lateSeconds = 0f, ActorId? actorId = null)
    {
        bool useActorId = actorId is ActorId who && who != ActorId.Nobody;
        if (useActorId)
            BindPendingThreatForActor(actorId!.Value);
        Threat threat = useActorId
            ? ActorThreatFor(actorId!.Value)
            : StandaloneThreatFor(creatureId);
        comingBuffer.Clear();
        if (activeOtherStrikes > 0)
        {
            int added = 0;
            if (useActorId)
            {
                ActorId self = actorId!.Value;
                foreach (KeyValuePair<ActorId, Threat> kv in actorThreats)
                {
                    if (kv.Key == self) continue;
                    comingBuffer.Add(new Coming(kv.Value, hitsInSeconds, IsShot: false));
                    if (++added >= activeOtherStrikes) break;
                }
            }
            else
            {
                foreach (KeyValuePair<int, Threat> kv in standaloneThreats)
                {
                    if (kv.Key == creatureId) continue;
                    comingBuffer.Add(new Coming(kv.Value, hitsInSeconds, IsShot: false));
                    if (++added >= activeOtherStrikes) break;
                }
            }
        }
        return playerPressure.HasTurn(
            threat,
            hitsInSeconds,
            lateSeconds,
            PlayerPressureValues.Patience,
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(comingBuffer));
    }

    /// <summary>Claims a spacing slot around the player from shared <see cref="MeleeCircle"/>.</summary>
    internal MeleeTurn ClaimMeleeTurn(
        int creatureId,
        Vector3 attackerFeet,
        float attackerRadius,
        Vector3 targetFeet,
        float targetRadius,
        float reach,
        bool inReach,
        ulong step,
        float seconds)
    {
        MeleeClaim claim = new(
            new MeleeBody((ulong)Math.Max(1, creatureId), attackerFeet, MathF.Max(0.25f, attackerRadius)),
            new MeleeBody(0UL, targetFeet, MathF.Max(0.25f, targetRadius)),
            MathF.Max(0.5f, reach),
            inReach,
            step,
            MathF.Max(0.001f, seconds),
            0f);
        return meleeCircle.Claim(in claim);
    }

    /// <summary>Releases a creature from <see cref="MeleeCircle"/> without dropping its active flinch/stagger state.</summary>
    internal void ReleaseMeleeSlot(int creatureId) => meleeCircle.Release((ulong)Math.Max(1, creatureId));

    /// <summary>Releases a creature from tracked <see cref="Doing"/>, <see cref="Pressure"/>, and <see cref="MeleeCircle"/> when dead or asleep.</summary>
    internal void ReleaseCreature(int creatureId, ActorId? actorId = null, bool clearPending = false)
    {
        if (actorId is ActorId who && who != ActorId.Nobody)
        {
            unboundActorDoings.Remove(who);
            if (actorThreats.Remove(who, out Threat? actorThreat))
                playerPressure.Drops(actorThreat);
            if (clearPending)
            {
                pendingActorDoings.Remove(who);
                pendingActorUnderWay.Remove(who);
                if (ledger is not null && ledger.Knows(who))
                {
                    ActorOrigin origin = ledger.OriginOf(who);
                    pendingOriginDoings.Remove(origin);
                    pendingOriginUnderWay.Remove(origin);
                    pendingOriginThreats.Remove(origin);
                }
            }
        }
        else
        {
            creatureDoings.Remove(creatureId);
            if (standaloneThreats.Remove(creatureId, out Threat? threat))
                playerPressure.Drops(threat);
        }
        meleeCircle.Release((ulong)Math.Max(1, creatureId));
    }

    /// <summary>
    /// Resolves a player melee swing OR <c>#12145</c> physical ballistic hit through shared <see cref="HitSteps{TOf}"/>,
    /// applies flinch/stagger/directional push on the target's <see cref="Doing"/>, and logs to <see cref="StrikeLog"/>.
    /// </summary>
    internal PlayerHitResolution ResolvePlayerBlow(in PlayerHitRequest req)
    {
        Vector3 delta = req.HitWorld - req.FromWorld;
        float distance = delta.Length();
        Vector3 way = req.Aim.LengthSquared() > 1e-6f
            ? Vector3.Normalize(req.Aim)
            : (distance > 1e-4f ? delta / distance : -Vector3.UnitZ);

        AttackOutcome rolled = req.CanMiss
            ? CombatRules.Resolve(req.Roll, req.Attack, req.Defence)
            : CombatRules.Resolve(CombatRules.MaximumRoll, req.Attack, req.Defence);

        Func<int, (bool Died, string Summary)> applyHarm = req.ApplyHarm;
        CombatExchange exchange = new(
            IsShot: req.IsShot,
            CanMiss: req.CanMiss,
            IsTargetHittable: true,
            Rolled: rolled,
            ApplyHarmCallback: dmg => applyHarm(dmg));

        Impact<CombatExchange> impact = new()
        {
            Of = exchange,
            Harm = rolled.Hit ? rolled.Damage : 0d,
            Way = way,
            Push = MathF.Max(0f, req.PushMetres),
            Heavy = req.Heavy || req.PushMetres >= HeavyPushThresholdMetres || rolled.Critical,
            Distance = distance,
        };

        Doing targetDoing = ResolveActorDoing(req.TargetActorId, req.TargetCreatureId);
        ReelValues targetReels = req.TargetReels;

        if (steps.May(ref impact))
        {
            steps.Meets(ref impact, targetDoing, in targetReels);
            if (!impact.Spared && impact.Turned < 1f && impact.Lost > 0d)
            {
                targetDoing.Takes(in impact, in targetReels);
            }
        }

        bool landed = !impact.Spared && impact.Turned < 1f && impact.Lost > 0d;
        int finalDamage = landed ? (int)Math.Round(impact.Lost) : 0;

        RecordLogEntry(
            by: "player",
            with: req.Weapon.Id,
            isShot: req.IsShot,
            whom: req.TargetName,
            landed: landed,
            damage: finalDamage,
            why: landed
                ? (rolled.Critical ? $"critical {finalDamage}" : $"hit {finalDamage}")
                : (string.IsNullOrEmpty(impact.Why) ? "missed" : impact.Why),
            metres: distance,
            from: req.FromWorld,
            to: req.HitWorld);

        return new PlayerHitResolution(
            Landed: landed,
            Critical: landed && rolled.Critical,
            Died: exchange.Died,
            Damage: finalDamage,
            TargetReaction: landed ? impact.Does : HitDoes.Nothing,
            PushVector: landed ? impact.Moves : Vector3.Zero,
            Summary: exchange.Summary);
    }

    /// <summary>
    /// Resolves an incoming creature strike against the player through shared <see cref="Guard"/> (including
    /// unarmed kung-fu parry timing), <see cref="HitSteps{TOf}"/>, <see cref="Doing"/>, <see cref="Pressure"/>, and <see cref="StrikeLog"/>.
    /// </summary>
    internal IncomingStrikeResolution ResolveCreatureStrike(in IncomingStrikeRequest req)
    {
        Vector3 delta = req.PlayerFeetWorld - req.StrikerWorld;
        float distance = delta.Length();
        Vector3 way = distance > 1e-4f ? delta / distance : -Vector3.UnitZ;

        AttackOutcome rolled = CombatRules.Resolve(req.Roll, req.Attack, req.PlayerDefence);
        int healthAfter = req.PlayerMaximumHealth;
        Func<int, int> applyPlayerHarm = req.ApplyPlayerHarm;
        CombatExchange exchange = new(
            IsShot: false,
            CanMiss: true,
            IsTargetHittable: req.PlayerCanBeHit,
            Rolled: rolled,
            ApplyHarmCallback: dmg =>
            {
                healthAfter = applyPlayerHarm(dmg);
                return (healthAfter <= 0, string.Empty);
            });

        Impact<CombatExchange> impact = new()
        {
            Of = exchange,
            Harm = rolled.Hit ? rolled.Damage : 0d,
            Way = way,
            Push = MathF.Max(0f, req.PushMetres),
            Heavy = req.Heavy || rolled.Critical,
            Distance = distance,
        };

        bool guarded = false;
        bool parried = false;
        bool guardBroke = false;
        string guardWhy = string.Empty;

        if (steps.May(ref impact))
        {
            // Evaluate Guard only if the incoming roll would hit (misses don't tire the player's guard).
            if (rolled.Hit)
            {
                string shownWeaponId = ShownWeapon.Id;
                bool guardForbidden = WeaponCatalog.IsFirearm(shownWeaponId);
                GuardNow now = BuildPlayerGuardNow(guardForbidden, req.EquippedGuardBonus);
                float offDegrees = Guard.Off(req.PlayerFeetWorld, req.PlayerForward, req.StrikerWorld);
                GuardedBlow blow = playerGuard.Meets(in now, offDegrees, req.GuardCost);

                // Patch's unarmed kung-fu parry rule (docs/fighting-in-code.md):
                // Empty hands parry weapons/claws only inside the fresh parry window; held unarmed guard fails against claws/weapons.
                if (string.Equals(shownWeaponId, WeaponCatalog.FistsId, StringComparison.OrdinalIgnoreCase)
                    && !req.StrikerUnarmed
                    && blow.Stops > 0f)
                {
                    if (blow.Up <= UnarmedParryWindowSeconds && blow.Fresh)
                    {
                        parried = true;
                        blow.Stops = 1f;
                        blow.Costs *= 0.5f;
                        guardWhy = "parried unarmed";
                    }
                    else
                    {
                        blow.Stops = 0f;
                        blow.Costs = 0f;
                        guardWhy = "hands up too long to parry claws";
                    }
                }

                GuardMet met = playerGuard.Takes(in now, ref blow);
                guardBreath = MathF.Max(0f, guardBreath - blow.Spends);
                guardBroke = met == GuardMet.Broke || blow.Breaks;
                guarded = blow.Stops > 0f;
                impact.Stops = blow.Stops;
                if (guarded && string.IsNullOrEmpty(guardWhy))
                    guardWhy = guardBroke ? "guard broke" : blow.Stops >= 0.99f ? "guarded" : "partly guarded";

                if (parried)
                {
                    // Parried attacker staggers open briefly.
                    Doing strikerDoing = ResolveActorDoing(req.StrikerActorId, req.CreatureId);
                    ReelValues strikerReels = DefaultCreatureReels;
                    strikerDoing.Takes(HitDoes.Stagger, -way * 0.45f, in strikerReels);
                    strikerDoing.Opens(UnarmedParryOpenSeconds);
                }
            }

            ReelValues pReels = PlayerReels;
            Doing pDoing = ActivePlayerDoing;
            steps.Meets(ref impact, pDoing, in pReels);
            if (!impact.Spared && impact.Turned < 1f && impact.Lost > 0d)
            {
                pDoing.Takes(in impact, in pReels);
                float lostShare = (float)Math.Clamp(impact.Lost / Math.Max(1, req.PlayerMaximumHealth), 0d, 1d);
                playerPressure.Hurt(lostShare);
            }
            else if (guardBroke)
            {
                Vector3 breakPush = way * 0.5f;
                pDoing.Takes(HitDoes.Stagger, breakPush, in pReels);
            }
        }

        bool landed = !impact.Spared && impact.Turned < 1f && impact.Lost > 0d;
        int finalDamage = landed ? (int)Math.Round(impact.Lost) : 0;
        string reason = landed
            ? (rolled.Critical ? $"critical {finalDamage}" : $"hit {finalDamage}")
            : (!string.IsNullOrEmpty(guardWhy) ? guardWhy : (string.IsNullOrEmpty(impact.Why) ? "missed" : impact.Why));

        if (OnBlowCue is not null && (parried || guarded || landed))
        {
            Vector3 localDir = ToCameraLocalDirection(way, req.PlayerForward);
            if (parried)
            {
                OnBlowCue(new BlowCue(BlowOutcome.Parried, RustyWorlds.Actors.Hands.Right, localDir, Weight: req.Heavy ? 1.3f : 1.0f));
            }
            else if (guarded)
            {
                OnBlowCue(new BlowCue(BlowOutcome.Blocked, RustyWorlds.Actors.Hands.Right, localDir, Weight: guardBroke ? 1.5f : (req.Heavy ? 1.25f : 0.95f)));
            }
            else
            {
                OnBlowCue(new BlowCue(BlowOutcome.Hurt, RustyWorlds.Actors.Hands.None, localDir, Weight: req.Heavy || rolled.Critical ? 1.35f : 1.0f));
            }
        }

        RecordLogEntry(
            by: req.StrikerName,
            with: "bite",
            isShot: false,
            whom: "player",
            landed: landed,
            damage: finalDamage,
            why: reason,
            metres: distance,
            from: req.StrikerWorld,
            to: req.PlayerFeetWorld);

        return new IncomingStrikeResolution(
            Landed: landed,
            Critical: landed && rolled.Critical,
            Guarded: guarded,
            Parried: parried,
            GuardBroke: guardBroke,
            Damage: finalDamage,
            HealthAfter: healthAfter,
            PlayerReaction: landed ? impact.Does : (guardBroke ? HitDoes.Stagger : HitDoes.Nothing),
            Reason: reason);
    }

    /// <summary>Resolves a cave-ecology creature-vs-creature bite on the shared <see cref="HitSteps{TOf}"/> road and logs to <see cref="StrikeLog"/>.</summary>
    internal CreatureBiteResolution ResolveCreatureBite(in CreatureBiteRequest req)
    {
        Vector3 delta = req.DefenderWorld - req.StrikerWorld;
        float distance = delta.Length();
        Vector3 way = req.Aim.LengthSquared() > 1e-6f
            ? Vector3.Normalize(req.Aim)
            : (distance > 1e-4f ? delta / distance : -Vector3.UnitZ);

        AttackOutcome rolled = CombatRules.Resolve(req.Roll, req.Attack, req.DefenderDefence);
        Func<int, bool> applyBiteHarm = req.ApplyHarm;
        CombatExchange exchange = new(
            IsShot: false,
            CanMiss: true,
            IsTargetHittable: true,
            Rolled: rolled,
            ApplyHarmCallback: dmg => (applyBiteHarm(dmg), string.Empty));

        Impact<CombatExchange> impact = new()
        {
            Of = exchange,
            Harm = rolled.Hit ? rolled.Damage : 0d,
            Way = way,
            Push = MathF.Max(0f, req.PushMetres),
            Heavy = req.Heavy || rolled.Critical,
            Distance = distance,
        };

        Doing defenderDoing = ResolveActorDoing(req.DefenderActorId, req.DefenderId);
        ReelValues defenderReels = req.DefenderReels;

        if (steps.May(ref impact))
        {
            steps.Meets(ref impact, defenderDoing, in defenderReels);
            if (!impact.Spared && impact.Turned < 1f && impact.Lost > 0d)
                defenderDoing.Takes(in impact, in defenderReels);
        }

        bool landed = !impact.Spared && impact.Turned < 1f && impact.Lost > 0d;
        int finalDamage = landed ? (int)Math.Round(impact.Lost) : 0;

        RecordLogEntry(
            by: req.StrikerName,
            with: "bite",
            isShot: false,
            whom: req.DefenderName,
            landed: landed,
            damage: finalDamage,
            why: landed ? $"bit {finalDamage}" : "missed",
            metres: distance,
            from: req.StrikerWorld,
            to: req.DefenderWorld);

        return new CreatureBiteResolution(
            Landed: landed,
            Critical: landed && rolled.Critical,
            Died: exchange.Died,
            Damage: finalDamage,
            DefenderReaction: landed ? impact.Does : HitDoes.Nothing,
            PushVector: landed ? impact.Moves : Vector3.Zero);
    }

    internal static GuardValues GuardValuesFor(int equippedGuardBonus)
    {
        int bonus = Math.Max(0, equippedGuardBonus);
        return new GuardValues
        {
            Rises = GuardRiseSeconds,
            Falls = GuardFallSeconds,
            CountsFrom = GuardCountsFrom,
            Covers = MathF.Min(110f, BaseGuardCoversDegrees + (bonus * GuardBonusCoversPerPoint)),
            Holds = BaseGuardHoldsSeconds + (bonus * GuardBonusHoldsPerPoint),
            Again = GuardAgainBreath,
        };
    }

    private Doing ActivePlayerDoing
    {
        get
        {
            if (!strikesOwnsActiveSwing && standaloneDoing.IsActing)
                return standaloneDoing;
            if (TryGetPlayerRosterDoing(out Doing rosterDoing))
            {
                return rosterDoing;
            }
            return standaloneDoing;
        }
    }

    private bool TryGetPlayerRosterDoing(out Doing rosterDoing)
    {
        if (playerId is ActorId pid && TryGetRosterActor(pid, out Actor? playerActor)
            && playerActor.TryGet(out Doing? found) && found is not null)
        {
            rosterDoing = found;
            return true;
        }
        rosterDoing = null!;
        return false;
    }

    private void EnsurePlayerGuardAttached()
    {
        if (playerId is ActorId pid && TryGetRosterActor(pid, out Actor? playerActor)
            && playerActor.TryGet(out Doing? rosterDoing))
        {
            if (!ReferenceEquals(rosterDoing.Guard, playerGuard))
                rosterDoing.Guard = playerGuard;
            rosterDoing.GuardTakes = RustyWorlds.Actors.Hands.Right;
            if (standaloneDoing.Guard is not null)
                standaloneDoing.Guard = null;
            return;
        }

        if (!ReferenceEquals(standaloneDoing.Guard, playerGuard))
            standaloneDoing.Guard = playerGuard;
        standaloneDoing.GuardTakes = RustyWorlds.Actors.Hands.Right;
    }

    private bool TryGetRosterActor(ActorId who, out Actor actor)
    {
        Roster? liveRoster = getRoster?.Invoke();
        if (liveRoster is not null && liveRoster.TryGet(who, out Actor? found) && found is not null)
        {
            actor = found;
            return true;
        }
        actor = null!;
        return false;
    }

    private Doing ResolveActorDoing(ActorId? actorId, int? creatureId)
    {
        if (actorId is ActorId who && who != ActorId.Nobody)
        {
            if (getRoster is null)
            {
                if (!unboundActorDoings.TryGetValue(who, out Doing? unboundDoing))
                    unboundActorDoings[who] = unboundDoing = new Doing();
                return unboundDoing;
            }
            EnsureStrikesBound();
            _ = BindRestoredActor(who);
            if (TryGetRosterActor(who, out Actor? actor))
            {
                if (!actor.TryGet(out Doing? rosterDoing))
                    actor.Add(rosterDoing = new Doing());
                return rosterDoing;
            }
            return new Doing();
        }
        return creatureId is int cid ? CreatureDoingFor(cid) : new Doing();
    }

    private GuardNow BuildPlayerGuardNow(bool guardForbidden, int equippedGuardBonus)
    {
        GuardHands hands = ActivePlayerDoing.Is switch
        {
            DoingIs.Strike => GuardHands.Taken,
            DoingIs.Warning or DoingIs.Committed or DoingIs.Recovery => GuardHands.GiveWay,
            _ => GuardHands.Free,
        };
        return new GuardNow
        {
            Values = GuardValuesFor(equippedGuardBonus),
            Breath = guardBreath,
            Hands = hands,
            Forbidden = guardForbidden || IsReeling,
        };
    }

    private Threat ActorThreatFor(ActorId who)
    {
        if (!actorThreats.TryGetValue(who, out Threat? threat))
        {
            threat = playerPressure.Adds();
            actorThreats[who] = threat;
        }
        return threat;
    }

    private Threat StandaloneThreatFor(int creatureId)
    {
        if (!standaloneThreats.TryGetValue(creatureId, out Threat? threat))
        {
            threat = playerPressure.Adds();
            standaloneThreats[creatureId] = threat;
        }
        return threat;
    }

    private void EnsureStrikesBound()
    {
        if (ledger is null || getRoster is null || getHarm is null || getBarriers is null) return;
        Roster? liveRoster = getRoster();
        Harm? liveHarm = getHarm();
        Barriers? live = getBarriers();
        if (liveRoster is null || liveHarm is null || live is null || ReferenceEquals(live, boundBarriers)) return;

        StrikesState? carriedStrikes = strikes?.Save();
        PressureState? carriedPressure = strikes is not null && playerId is ActorId pid ? strikes.KeepsPressure(pid) : null;
        LitState[]? carriedLit = blasts is Blasts previousBlasts && previousBlasts.Lit.Length > 0
            ? previousBlasts.Save()
            : null;
        boundBarriers = live;
        strikes = new Strikes(ledger, liveRoster, liveHarm, live, this) { Log = log, Yields = yields };
        blasts = new Blasts(strikes, this);
        blastsOverlayOwner = null;
        blastsOverlay = null;
        if (carriedStrikes is not null && (carriedStrikes.UnderWay.Count > 0 || carriedStrikes.Shots.Count > 0 || carriedStrikes.NextDeed > 1UL))
            _ = strikes.Restore(carriedStrikes, ResolveAttackForRestore);
        if (carriedPressure is not null && playerId is ActorId pid2)
            strikes.Restores(pid2, carriedPressure);
        if (carriedLit is { Length: > 0 } && LiveBlastsSink is ILiveBlastSink blastSink)
        {
            _ = blasts.Restore(carriedLit, blastSink.ResolveCharge);
        }
    }

    private void RecordLogEntry(
        string by,
        string with,
        bool isShot,
        string whom,
        bool landed,
        double damage,
        string why,
        float metres,
        Vector3 from,
        Vector3 to)
    {
        if (!log.IsOn) return;
        log.Add(new LoggedStrike
        {
            By = by,
            With = with,
            IsShot = isShot,
            Whom = whom,
            WasMeant = true,
            Struck = landed ? [new Hit(whom, damage)] : [],
            Why = why,
            Metres = metres,
            From = from,
            To = to,
        });
    }

    private static HitSteps<CombatExchange> BuildHitSteps()
    {
        HitSteps<CombatExchange> built = new()
        {
            Allows = (ref Impact<CombatExchange> hit) =>
            {
                if (!hit.Of.IsTargetHittable)
                    hit.Spare("protected");
            },
            Aside = (ref Impact<CombatExchange> hit) =>
            {
                if (hit.Of.CanMiss && !hit.Of.Rolled.Hit)
                    hit.TurnAside(1f, "missed");
            },
            Harm = (ref Impact<CombatExchange> hit) =>
            {
                if (hit.Spared || hit.Turned >= 1f) return;
                double afterGuard = hit.Harm * Math.Clamp(1d - hit.Stops, 0d, 1d);
                int damage = afterGuard > 0d ? Math.Max(0, (int)Math.Round(afterGuard)) : 0;
                if (damage <= 0)
                {
                    hit.Lost = 0d;
                    return;
                }
                (bool died, string summary) = hit.Of.ApplyHarmCallback(damage);
                hit.Of.Died = died;
                hit.Of.Summary = summary;
                hit.Lost = damage;
                hit.Fells = died;
            },
        };

        // Close-range black-powder burn bonus (< 2 m muzzle flash on firearms, docs/fighting-in-code.md).
        built.After(HitStep.Armour, "powder burn", (ref Impact<CombatExchange> hit) =>
        {
            if (hit.Of.IsShot && hit.Distance < PowderBurnRangeMetres && !hit.Spared && hit.Turned < 1f && hit.Harm > 0d)
                hit.Harm += PowderBurnBonusDamage;
        });

        return built;
    }

    private HitSteps<BlowAt> BuildStrikeSteps()
    {
        HitSteps<BlowAt> built = new()
        {
            Push = (ref Impact<BlowAt> hit) =>
            {
                if (pendingStrikePlans.TryGetValue(hit.Of.Met, out LiveBlowPlan plan) && plan.Critical && hit.Does == HitDoes.Flinch)
                    hit.Does = HitDoes.Stagger;
            },
        };
        built.After(HitStep.Push, "wandering-post-hit", (ref Impact<BlowAt> hit) =>
        {
            (ActorId striker, Attack with, ActorId met) = hit.Of;
            if (pendingStrikePlans.Remove(met, out LiveBlowPlan plan)
                && !hit.Spared
                && hit.Turned < 1f
                && hit.Lost > 0d)
            {
                hitAnyThisSwing = true;
                LiveMelee?.OnActorStruck(
                    striker,
                    met,
                    ResolveWeaponForDeed(with.Name),
                    activeSwingAim,
                    in plan,
                    in hit);
            }
            else if (pendingBlastPlans.Remove(met, out LiveBlastPlan blastPlan)
                && !hit.Spared
                && hit.Turned < 1f
                && hit.Lost > 0d)
            {
                LiveBlastsSink?.OnActorBlasted(met, in blastPlan, in hit);
                // BlastModule delivers explosive player knockback as a genuine velocity impulse via ApplyCombatKnockback;
                // clear hit.Moves so Strikes' subsequent Doing.Takes does not also queue a duplicate Doing.Goes shove (#13193).
                if (blastPlan.IsPlayer && LiveBlastsSink is not null)
                    hit.Moves = Vector3.Zero;
            }
        });
        return built;
    }

    private WeaponDefinition? ResolveWeaponOrNull(string deed)
    {
        if (string.Equals(activeSwingWeapon.Id, deed, StringComparison.OrdinalIgnoreCase))
            return activeSwingWeapon;
        return WeaponCatalog.Find(deed) ?? ResolveExtraWeapon?.Invoke(deed);
    }

    private WeaponDefinition ResolveWeaponForDeed(string deed) =>
        ResolveWeaponOrNull(deed) ?? activeSwingWeapon;

    private Attack? ResolveAttackForRestore(ActorId who, string name)
    {
        if (string.Equals(name, ThrowChargeDeed, StringComparison.OrdinalIgnoreCase)
            && LiveBlastsSink is ILiveBlastSink blastSink)
        {
            return blastSink.BuildThrowAttack(activeThrowSpeed > 0f ? activeThrowSpeed : 11.5f, out _);
        }

        WeaponDefinition? def = ResolveWeaponOrNull(name);
        if (def is null) return null;
        return BuildWeaponAttack(who, def);
    }

    private Attack BuildWeaponAttack(ActorId who, WeaponDefinition def)
    {
        bool forcedBreakFree = who == playerId && activeSwingTarget.HasValue;
        float reach = forcedBreakFree && activeSwingReachOverride is float forcedReach
            ? MathF.Max(def.ReachMetres, forcedReach)
            : def.ReachMetres;
        float halfArc = forcedBreakFree
            ? MathF.PI
            : MathF.Max(MinimumHalfArcRadians, def.ArcHalfAngleDegrees * DegreesToRadians);
        int most = forcedBreakFree ? 1 : def.MaxTargetsPerSwing;
        Hands actionHands = WeaponCatalog.ActionHandsFor(def.Id, IsStockAttached?.Invoke(def.Id) == true);
        return new Attack(
            def.Id,
            reach,
            MathF.Max(0.01f, def.WindupSeconds),
            MathF.Max(0.01f, def.RecoverySeconds))
        {
            Hands = actionHands,
            Starts = DefaultAttackStartHeightShare,
            Lasts = MathF.Max(0.01f, def.ActiveSeconds),
            HalfArc = halfArc,
            Most = most,
            Way = Vector3.UnitZ,
            Push = def.KnockbackMetres,
            Heavy = def.KnockbackMetres >= HeavyPushThresholdMetres,
        };
    }

    // --- IStrikeRules (backing live RustyWorlds.Actors.Strikes, #13109 R13109-1) ---
    HitSteps<BlowAt>? IStrikeRules.Steps => strikeSteps;

    public Attack? AttackOf(ActorId who, Actor actor, string deed, out string? refusal)
    {
        refusal = null;
        if (string.Equals(deed, ThrowChargeDeed, StringComparison.OrdinalIgnoreCase)
            && LiveBlastsSink is ILiveBlastSink blastSink)
        {
            return blastSink.BuildThrowAttack(activeThrowSpeed, out refusal);
        }

        WeaponDefinition? def = ResolveWeaponOrNull(deed);
        return def is null ? null : BuildWeaponAttack(who, def);
    }

    public bool LetsGo(ActorId who, Actor actor, Attack attack) =>
        attack.Throws is not null && LiveBlastsSink is ILiveBlastSink blastSink
            ? blastSink.OnThrowReleased(who, attack)
            : true;

    public Blow? BlowOf(ActorId who, Attack attack, ActorId met, out string? why)
    {
        why = null;
        WeaponDefinition weapon = ResolveWeaponForDeed(attack.Name);
        if (LiveMelee is ILiveMeleeSink sink)
        {
            LiveBlowPlan plan = sink.PlanBlow(who, met, weapon, activeSwingAim);
            if (!plan.Allowed)
            {
                why = plan.MissReason;
                return null;
            }
            struckActorsThisSwing++;
            if (!plan.Hit)
            {
                why = string.IsNullOrEmpty(plan.MissReason) ? "missed" : plan.MissReason;
                sink.OnActorMissed(who, met, weapon, activeSwingAim, in plan);
                return null;
            }
            pendingStrikePlans[met] = plan;
            hitAnyThisSwing = true;
            return new Blow(Math.Max(1, plan.Damage), weapon.Id, who);
        }

        return new Blow(Math.Max(1, weapon.Power), attack.Name, who);
    }

    public bool Spares(ActorId who, ActorId met) =>
        who == met
        || (who == playerId && activeSwingTarget is ActorId forcedTarget && met != forcedTarget)
        || (LiveMelee?.ShouldSpare(who, met, activeSwingWeapon, activeSwingAim, struckActorsThisSwing) ?? false);

    public Vector3? OriginOf(ActorId who, Attack attack, in Standing own) =>
        who == playerId ? PlayerGazeEyes?.Invoke() : null;

    public ReelValues ReelsOf(ActorId who, Actor actor) =>
        who == playerId
            ? PlayerReels
            : LiveMelee?.ReelsFor(who, actor) ?? DefaultCreatureReels;

    public void Breakables(string place, Vector3 near, float radius, List<Breakable> into)
    {
        LiveMelee?.CollectBreakables(place, near, radius, into);
        LiveBlastsSink?.CollectBreakables(place, near, radius, into);
    }

    public void Struck(ActorId who, Attack attack, Breakable thing)
    {
        hitAnyThisSwing = true;
        if (who == playerId && OnBlowCue is not null)
        {
            Hands cueHand = attack.Hands == RustyWorlds.Actors.Hands.None ? RustyWorlds.Actors.Hands.Right : attack.Hands;
            OnBlowCue(new BlowCue(BlowOutcome.HitLoose, cueHand, -Vector3.UnitZ, Weight: 0.85f));
        }
        if (LiveBlastsSink?.TryStrikeBreakable(who, thing) == true) return;
        LiveMelee?.OnBreakableStruck(who, ResolveWeaponForDeed(attack.Name), thing);
    }

    private static Vector3 ToCameraLocalDirection(Vector3 worldDirection, Vector3 playerForward)
    {
        Vector3 dir = worldDirection.LengthSquared() > 1e-6f ? Vector3.Normalize(worldDirection) : Vector3.UnitZ;
        Vector3 forward = playerForward.LengthSquared() > 1e-6f ? Vector3.Normalize(playerForward) : -Vector3.UnitZ;
        Vector3 rawRight = Vector3.Cross(forward, Vector3.UnitY);
        Vector3 right = rawRight.LengthSquared() > 1e-6f ? Vector3.Normalize(rawRight) : Vector3.UnitX;
        Vector3 up = Vector3.Cross(right, forward);
        return new Vector3(Vector3.Dot(dir, right), Vector3.Dot(dir, up), -Vector3.Dot(dir, forward));
    }

    public PressureValues? PressureOn(ActorId who, Actor actor) => null;

    // --- IBlastRules (backing live RustyWorlds.Actors.Blasts, #13111) ---
    Blow? IBlastRules.BlowOf(in Burst blast, ActorId met, float share, out string? why)
    {
        why = null;
        if (LiveBlastsSink is not ILiveBlastSink sink) return null;
        LiveBlastPlan plan = sink.PlanBlastBlow(in blast, met, share);
        if (!plan.Allowed || plan.Damage <= 0)
        {
            why = string.IsNullOrEmpty(plan.MissReason) ? "spared" : plan.MissReason;
            return null;
        }
        pendingBlastPlans[met] = plan;
        return new Blow(plan.Damage, blast.Of.Name, blast.By ?? ActorId.Nobody);
    }

    bool IBlastRules.Spares(in Burst blast, ActorId met) =>
        LiveBlastsSink?.ShouldSpare(in blast, met) ?? true;

    SetsOff? IBlastRules.Reached(in Burst blast, in Breakable thing, float share)
    {
        if (LiveBlastsSink is ILiveBlastSink sink)
        {
            SetsOff? chain = sink.OnBreakableReached(in blast, in thing, share);
            if (chain is not null) return chain;
        }
        if (share > 0f)
            LiveMelee?.OnBreakableStruck(blast.By ?? ActorId.Nobody, WeaponCatalog.Hatchet, thing);
        return null;
    }

    void IBlastRules.WentOff(in Burst blast, ReadOnlySpan<BurstMet> met)
    {
        pendingBlastPlans.Clear();
        LiveBlastsSink?.OnBlastWentOff(in blast, met);
    }

    /// <summary>Per-exchange payload carried through <see cref="HitSteps{TOf}"/>.</summary>
    internal sealed class CombatExchange(
        bool IsShot,
        bool CanMiss,
        bool IsTargetHittable,
        AttackOutcome Rolled,
        Func<int, (bool Died, string Summary)> ApplyHarmCallback)
    {
        internal bool IsShot { get; } = IsShot;
        internal bool CanMiss { get; } = CanMiss;
        internal bool IsTargetHittable { get; } = IsTargetHittable;
        internal AttackOutcome Rolled { get; } = Rolled;
        internal Func<int, (bool Died, string Summary)> ApplyHarmCallback { get; } = ApplyHarmCallback;
        internal bool Died { get; set; }
        internal string Summary { get; set; } = string.Empty;
    }
}
