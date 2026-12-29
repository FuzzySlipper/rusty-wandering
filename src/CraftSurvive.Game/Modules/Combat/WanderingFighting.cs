using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Rpg;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Developing;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Outcome of advancing <see cref="WanderingFighting"/> by one simulation step (#13109).</summary>
internal readonly record struct FightingStepOutcome(
    bool ActiveWindow,
    bool HitPeak,
    Vector3 PlayerPush,
    bool GuardRose,
    bool GuardBroke);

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
    Func<int, (bool Died, string Summary)> ApplyHarm);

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
    Func<int, int> ApplyPlayerHarm);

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
    Func<int, bool> ApplyHarm);

/// <summary>Result of resolving a creature-vs-creature bite through <see cref="HitSteps{TOf}"/>.</summary>
internal readonly record struct CreatureBiteResolution(
    bool Landed,
    bool Critical,
    bool Died,
    int Damage,
    HitDoes DefenderReaction,
    Vector3 PushVector);

/// <summary>
/// Single product owner of Rusty Worlds' shared melee and combat road in Wandering Years (#13109):
/// replaces prototype <c>MeleeSwingMachine</c> with <see cref="Doing"/> + <see cref="BlowTimes"/>,
/// <see cref="Guard"/>, <see cref="HitSteps{TOf}"/>, <see cref="Pressure"/>, <see cref="MeleeCircle"/>,
/// <see cref="Strikes"/>, <see cref="StrikeLog"/>, and <see cref="BlowsOverlay"/>.
/// <para>
/// Both melee swings and <c>#12145</c> physical <see cref="BallisticsModule"/> impacts flow through
/// the same <see cref="HitSteps{TOf}"/> and <see cref="StrikeLog"/> while preserving Patch's
/// "only intended deaths" rule (<c>GameActors.Harm</c> stays the sole health mutator).
/// </para>
/// </summary>
internal sealed class WanderingFighting : IStrikeRules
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
    internal const float OverlayReachMetres = 32f;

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
    private readonly StrikeLog log;
    private readonly HitSteps<CombatExchange> steps;
    private Doing playerDoing = new();
    private Guard playerGuard = new();
    private readonly Pressure playerPressure = new(PlayerPressureValues);
    private readonly MeleeCircle meleeCircle;
    private readonly Dictionary<int, Doing> creatureDoings = [];
    private readonly Dictionary<int, Threat> creatureThreats = [];
    private readonly List<Coming> comingBuffer = [];

    private Barriers? boundBarriers;
    private Strikes? strikes;
    private BlowsOverlay? blowsOverlay;

    private WeaponDefinition equipped = WeaponCatalog.Blade;
    private WeaponDefinition activeSwingWeapon = WeaponCatalog.Blade;
    private int swingCount;
    private bool hitAnyThisSwing;
    private bool guardPressed;
    private float guardBreath = MaxGuardBreath;
    private int lastEquippedGuardBonus;
    private Vector3 pendingPlayerKnockbackImpulse;

    /// <summary>
    /// Creates a <see cref="WanderingFighting"/> owner. Supplying <paramref name="ledger"/>, <paramref name="getRoster"/>,
    /// <paramref name="getHarm"/>, and <paramref name="getBarriers"/> binds a live <see cref="RustyWorlds.Actors.Strikes"/>
    /// instance and <see cref="BlowsOverlay"/>; omitting them runs the same <see cref="Doing"/>, <see cref="Guard"/>,
    /// <see cref="HitSteps{TOf}"/>, <see cref="Pressure"/>, <see cref="MeleeCircle"/>, and <see cref="StrikeLog"/> in
    /// standalone unit tests.
    /// </summary>
    internal WanderingFighting(
        Ledger? ledger = null,
        Func<Roster?>? getRoster = null,
        Func<Harm?>? getHarm = null,
        Func<Barriers?>? getBarriers = null,
        Func<ActorId, string>? nameOfActor = null,
        Func<MeleeBody, Vector3, float, bool>? circleReachable = null)
    {
        this.ledger = ledger;
        this.getRoster = getRoster;
        this.getHarm = getHarm;
        this.getBarriers = getBarriers;
        log = new StrikeLog(nameOfActor ?? (id => id.ToString()));
        CircleReachable = circleReachable;
        meleeCircle = new MeleeCircle(
            CreatureCircleTuning,
            (target, point, radius) => CircleReachable?.Invoke(target, point, radius) ?? true);
        steps = BuildHitSteps();
    }

    /// <summary>Optional live spatial reachability predicate for <see cref="MeleeCircle"/> slots (wall &amp; floor check).</summary>
    internal Func<MeleeBody, Vector3, float, bool>? CircleReachable { get; set; }

    /// <summary>Equipped player weapon definition (replaces <c>MeleeSwingMachine.Equipped</c>).</summary>
    internal WeaponDefinition Equipped => equipped;

    /// <summary>Weapon driving the active swing cadence (supports firearm bayonet/buttstock overrides).</summary>
    internal WeaponDefinition ActiveSwingWeapon => Busy ? activeSwingWeapon : equipped;

    /// <summary>Shared Rusty Worlds <see cref="Doing"/> state for the player.</summary>
    internal Doing PlayerDoing => playerDoing;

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
    internal bool IsReeling => playerDoing.Is is DoingIs.Flinch or DoingIs.Stagger;

    /// <summary>True while a swing (Windup/Active/Recovery) is under way or the player is reeling from a hit.</summary>
    internal bool Busy => playerDoing.Is is DoingIs.Warning or DoingIs.Committed or DoingIs.Strike or DoingIs.Recovery or DoingIs.Flinch or DoingIs.Stagger;

    /// <summary>Current melee swing phase mapped directly from shared <see cref="Doing.Is"/>.</summary>
    internal MeleeSwingPhase Phase => playerDoing.Is switch
    {
        DoingIs.Warning or DoingIs.Committed => MeleeSwingPhase.Windup,
        DoingIs.Strike => MeleeSwingPhase.Active,
        DoingIs.Recovery => MeleeSwingPhase.Recovery,
        _ => MeleeSwingPhase.Idle,
    };

    /// <summary>Elapsed seconds into the current swing, derived from <see cref="Doing.Is"/> and <see cref="Doing.Lasted"/>.</summary>
    internal float Elapsed => playerDoing.Is switch
    {
        DoingIs.Warning or DoingIs.Committed => playerDoing.Lasted,
        DoingIs.Strike => activeSwingWeapon.WindupSeconds + playerDoing.Lasted,
        DoingIs.Recovery => activeSwingWeapon.WindupSeconds + activeSwingWeapon.ActiveSeconds + playerDoing.Lasted,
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

    /// <summary>Selects a weapon when idle (returns false if busy or unknown).</summary>
    internal bool Select(string weaponId)
    {
        if (Busy) return false;
        WeaponDefinition? next = WeaponCatalog.Find(weaponId);
        if (next is null) return false;
        equipped = next;
        return true;
    }

    /// <summary>Cycles to the next weapon in <see cref="WeaponCatalog"/> when idle.</summary>
    internal WeaponDefinition CycleWeapon()
    {
        if (Busy) return equipped;
        equipped = WeaponCatalog.NextAfter(equipped);
        return equipped;
    }

    /// <summary>Begins a melee, firearm, or bayonet/buttstock swing driven by shared <see cref="Doing"/> + <see cref="BlowTimes"/>.</summary>
    internal bool BeginSwing(WeaponDefinition? overrideWeapon = null)
    {
        if (Busy) return false;
        WeaponDefinition profile = overrideWeapon ?? equipped;
        activeSwingWeapon = profile;
        BlowTimes times = new(
            Back: MathF.Max(0.01f, profile.WindupSeconds),
            Strike: MathF.Max(0.01f, profile.ActiveSeconds),
            Recovery: MathF.Max(0.01f, profile.RecoverySeconds));
        playerGuard.Swings();
        playerDoing.Begin(in times);
        hitAnyThisSwing = false;
        swingCount++;
        return true;
    }

    /// <summary>Marks that the current swing struck a target.</summary>
    internal void Landed() => hitAnyThisSwing = true;

    /// <summary>Cancels any active swing, reel, or guard (on room switch, restart, or weapon force-equip).</summary>
    internal void Reset()
    {
        playerDoing = new Doing();
        playerGuard = new Guard();
        guardPressed = false;
        guardBreath = MaxGuardBreath;
        hitAnyThisSwing = false;
        activeSwingWeapon = equipped;
        pendingPlayerKnockbackImpulse = Vector3.Zero;
    }

    /// <summary>
    /// Advances player <see cref="Doing"/>, <see cref="Guard"/>, <see cref="Pressure"/>, tracked creature
    /// <see cref="Doing"/> states, <see cref="Strikes"/>, and <see cref="StrikeLog"/> by <paramref name="deltaSeconds"/>.
    /// </summary>
    internal FightingStepOutcome Step(float deltaSeconds, bool wantsGuard = false, bool guardForbidden = false, int equippedGuardBonus = 0)
    {
        lastEquippedGuardBonus = equippedGuardBonus;
        if (deltaSeconds <= 0f)
            return new FightingStepOutcome(false, false, Vector3.Zero, false, false);

        EnsureStrikesBound();
        log.Step(deltaSeconds);
        strikes?.Step(deltaSeconds);
        playerPressure.Step(deltaSeconds);

        // 1. Update player Guard edges & step Guard state.
        bool want = wantsGuard && !guardForbidden;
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

        GuardNow guardNow = BuildPlayerGuardNow(guardForbidden, equippedGuardBonus);
        GuardStep guardStep = playerGuard.Step(deltaSeconds, in guardNow);
        if (guardStep.Spends > 0f)
            guardBreath = MathF.Max(0f, guardBreath - guardStep.Spends);
        else
            guardBreath = MathF.Min(MaxGuardBreath, guardBreath + (GuardBreathRegenPerSecond * deltaSeconds));

        if (guardStep.Rose && playerDoing.IsUnderWay && playerDoing.Is != DoingIs.Strike)
        {
            // Guarding during early windup or recovery cleanly breaks off the swing.
            playerDoing.Stops();
            hitAnyThisSwing = false;
        }

        // 2. Step player Doing across exact phase transition boundaries (including zero-hold Committed -> Strike).
        bool activeWindow = playerDoing.Is == DoingIs.Strike;
        bool hitPeak = false;
        float left = deltaSeconds;
        for (int iter = 0; iter < 8 && (left > 0f || (playerDoing.Is == DoingIs.Committed && playerDoing.Until <= 0f)); iter++)
        {
            float prevLeft = left;
            DoingStep step = playerDoing.Step(left);
            _ = playerDoing.Goes();
            if (playerDoing.Is == DoingIs.Strike)
                activeWindow = true;
            if (step.Hits)
            {
                activeWindow = true;
                hitPeak = true;
            }
            left = step.Left;
            if (left <= 0f && !(playerDoing.Is == DoingIs.Committed && playerDoing.Until <= 0f))
                break;
            if (!step.Commits && !step.Hits && !step.Ends && left >= prevLeft - 1e-6f && left > 0f)
                break;
        }
        Vector3 playerPush = pendingPlayerKnockbackImpulse;
        pendingPlayerKnockbackImpulse = Vector3.Zero;

        // 3. Step tracked creature Doing states (flinch/stagger timers).
        if (creatureDoings.Count > 0)
        {
            foreach (Doing creatureDoing in creatureDoings.Values)
            {
                if (creatureDoing.Is == DoingIs.Free && !creatureDoing.IsPushed) continue;
                float cLeft = deltaSeconds;
                for (int iter = 0; iter < 8 && (cLeft > 0f || (creatureDoing.Is == DoingIs.Committed && creatureDoing.Until <= 0f)); iter++)
                {
                    float prevCLeft = cLeft;
                    DoingStep step = creatureDoing.Step(cLeft);
                    _ = creatureDoing.Goes();
                    cLeft = step.Left;
                    if (cLeft <= 0f && !(creatureDoing.Is == DoingIs.Committed && creatureDoing.Until <= 0f)) break;
                    if (!step.Commits && !step.Hits && !step.Ends && cLeft >= prevCLeft - 1e-6f && cLeft > 0f) break;
                }
            }
        }

        return new FightingStepOutcome(activeWindow, hitPeak, playerPush, guardStep.Rose, guardStep.Broke);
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

    /// <summary>True while <paramref name="creatureId"/> is staggered or open from a heavy hit or parry.</summary>
    internal bool IsCreatureStaggered(int creatureId) =>
        creatureDoings.TryGetValue(creatureId, out Doing? doing) && (doing.Is == DoingIs.Stagger || doing.IsOpen);

    /// <summary>Updates shared <see cref="Pressure"/> sight awareness for a pursuing creature.</summary>
    internal void NoticeThreat(int creatureId, Vector3 playerFeetWorld, Vector3 playerForward, Vector3 creatureFeetWorld, bool clearSight)
    {
        Threat threat = ThreatFor(creatureId);
        if (clearSight && !Pressure.Unseen(playerFeetWorld, playerForward, creatureFeetWorld))
            threat.Noticed();
    }

    /// <summary>
    /// Asks shared <see cref="Pressure"/> whether <paramref name="creatureId"/> has a turn to strike the player now.
    /// Keeps solo/pair encounters responsive while preventing simultaneous multi-creature dogpiles.
    /// </summary>
    internal bool HasCreatureTurn(int creatureId, float hitsInSeconds, int activeOtherStrikes, float lateSeconds = 0f)
    {
        Threat threat = ThreatFor(creatureId);
        comingBuffer.Clear();
        if (activeOtherStrikes > 0)
        {
            int added = 0;
            foreach (KeyValuePair<int, Threat> kv in creatureThreats)
            {
                if (kv.Key == creatureId) continue;
                comingBuffer.Add(new Coming(kv.Value, hitsInSeconds, IsShot: false));
                if (++added >= activeOtherStrikes) break;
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
    internal void ReleaseCreature(int creatureId)
    {
        creatureDoings.Remove(creatureId);
        if (creatureThreats.Remove(creatureId, out Threat? threat))
            playerPressure.Drops(threat);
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

        Doing targetDoing = req.TargetCreatureId is int cid ? CreatureDoingFor(cid) : new Doing();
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
                bool guardForbidden = WeaponCatalog.IsFirearm(equipped.Id);
                GuardNow now = BuildPlayerGuardNow(guardForbidden, req.EquippedGuardBonus);
                float offDegrees = Guard.Off(req.PlayerFeetWorld, req.PlayerForward, req.StrikerWorld);
                GuardedBlow blow = playerGuard.Meets(in now, offDegrees, req.GuardCost);

                // Patch's unarmed kung-fu parry rule (docs/fighting-in-code.md):
                // Empty hands parry weapons/claws only inside the fresh parry window; held unarmed guard fails against claws/weapons.
                if (string.Equals(equipped.Id, WeaponCatalog.FistsId, StringComparison.OrdinalIgnoreCase)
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
                    Doing strikerDoing = CreatureDoingFor(req.CreatureId);
                    ReelValues strikerReels = DefaultCreatureReels;
                    strikerDoing.Takes(HitDoes.Stagger, -way * 0.45f, in strikerReels);
                    strikerDoing.Opens(UnarmedParryOpenSeconds);
                }
            }

            ReelValues pReels = PlayerReels;
            steps.Meets(ref impact, playerDoing, in pReels);
            if (!impact.Spared && impact.Turned < 1f && impact.Lost > 0d)
            {
                playerDoing.Takes(in impact, in pReels);
                QueuePlayerKnockback(impact.Moves);
                float lostShare = (float)Math.Clamp(impact.Lost / Math.Max(1, req.PlayerMaximumHealth), 0d, 1d);
                playerPressure.Hurt(lostShare);
            }
            else if (guardBroke)
            {
                Vector3 breakPush = way * 0.5f;
                playerDoing.Takes(HitDoes.Stagger, breakPush, in pReels);
                QueuePlayerKnockback(breakPush);
            }
        }

        bool landed = !impact.Spared && impact.Turned < 1f && impact.Lost > 0d;
        int finalDamage = landed ? (int)Math.Round(impact.Lost) : 0;
        string reason = landed
            ? (rolled.Critical ? $"critical {finalDamage}" : $"hit {finalDamage}")
            : (!string.IsNullOrEmpty(guardWhy) ? guardWhy : (string.IsNullOrEmpty(impact.Why) ? "missed" : impact.Why));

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

        Doing defenderDoing = CreatureDoingFor(req.DefenderId);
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

    private void QueuePlayerKnockback(Vector3 moveMetres)
    {
        Vector3 planar = new(moveMetres.X, 0f, moveMetres.Z);
        float len = planar.Length();
        if (len <= 1e-4f) return;
        float speed = MathF.Min(MaxPlayerKnockbackSpeed, len * PlayerKnockbackImpulsePerMetre);
        pendingPlayerKnockbackImpulse += (planar / len) * speed;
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

    private GuardNow BuildPlayerGuardNow(bool guardForbidden, int equippedGuardBonus)
    {
        GuardHands hands = playerDoing.Is switch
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

    private Threat ThreatFor(int creatureId)
    {
        if (!creatureThreats.TryGetValue(creatureId, out Threat? threat))
        {
            threat = playerPressure.Adds();
            creatureThreats[creatureId] = threat;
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

        boundBarriers = live;
        strikes = new Strikes(ledger, liveRoster, liveHarm, live, this) { Log = log };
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

    // --- IStrikeRules (backing live RustyWorlds.Actors.Strikes) ---
    public Attack? AttackOf(ActorId who, Actor actor, string deed, out string? refusal)
    {
        refusal = null;
        WeaponDefinition? def = WeaponCatalog.Find(deed);
        if (def is null) return null;
        return new Attack(def.Id, def.ReachMetres, def.WindupSeconds, def.RecoverySeconds)
        {
            Lasts = def.ActiveSeconds,
            HalfArc = def.ArcHalfAngleDegrees,
            Most = def.MaxTargetsPerSwing,
            Push = def.KnockbackMetres,
            Heavy = def.KnockbackMetres >= HeavyPushThresholdMetres,
        };
    }

    public Blow? BlowOf(ActorId who, Attack attack, ActorId met, out string? why)
    {
        why = null;
        WeaponDefinition? def = WeaponCatalog.Find(attack.Name);
        int power = def?.Power ?? 5;
        return new Blow(Math.Max(1, power), attack.Name, who);
    }

    public bool Spares(ActorId who, ActorId met) => who == met;

    public ReelValues ReelsOf(ActorId who, Actor actor) => DefaultCreatureReels;

    public PressureValues? PressureOn(ActorId who, Actor actor) => null;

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
