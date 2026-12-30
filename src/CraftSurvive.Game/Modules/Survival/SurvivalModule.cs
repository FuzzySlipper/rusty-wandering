using System.Globalization;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Living;
using RustyWorlds.Moving;

namespace CraftSurvive.Game.Modules.Survival;

/// <summary>
/// The one owner of the player's survival tracks: hunger, weather wetness/chill, and shared
/// <see cref="RustyWorlds.Moving.Airway"/> oxygen/drowning (#13244). Hunger and weather advance by
/// <see cref="SurvivalRules"/> at the world's difficulty, while submerged airway tracking, oxygen
/// draining/recovery, drowning consequence policy (flowing cleanly through <see cref="Harm"/> while
/// respecting protected actors), and unseen time-advance refusal run through shared <see cref="Airway"/>
/// over <see cref="Bodies"/>. Publishes tracks to the UI and hands the latest tracks to <see cref="Holdings"/>
/// plus <see cref="SaveManifest.PlayerAirway"/> so persistence stays atomic and reload-invariant.
/// </summary>
internal sealed class SurvivalModule : IProductModule
{
    /// <summary>Five seconds at 60 Hz, used only when running standalone without <see cref="ExpeditionAutosave"/>.</summary>
    internal const long SaveIntervalSteps = 300;

    /// <summary>Offset for standalone periodic saves (#10907).</summary>
    internal const long SaveOffsetSteps = 100;

    /// <summary>Wetness and chill are published as whole percents.</summary>
    private const double UiPercent = 100d;

    private readonly Holdings holdings;
    private readonly PlayerVitals vitals;
    private readonly Func<bool> headSubmerged;
    private readonly Func<bool> airwaysSubmerged;
    private readonly Func<bool> collidersPending;
    private readonly Func<bool> relocatedHomeOnContinue;
    private readonly Func<bool> sprinting;
    private readonly WorldConditionsModule conditions;
    private readonly ProductUiPublisher ui;
    private readonly Func<double> nearestHostileMetres;
    private readonly Func<WeatherExposure> weather;
    private readonly Func<string> weatherName;
    private readonly GameActors? actors;
    private readonly Airway? airway;
    private readonly ProductSaveSlot<PlayerAirwaySnapshot>? airwaySlot;

    private SurvivalState state = SurvivalState.Fresh;
    private Difficulty lastSyncedDifficulty;
    private int lastHealth = -1;
    private long lastSaveStep = long.MinValue;
    private SurvivalUiFacts? published;
    private SurvivalHarmTracker harm;
    private long regained;
    private long lost;
    private double pendingDrowningLost;

    internal SurvivalModule(
        Holdings holdings,
        PlayerController player,
        WorldConditionsModule conditions,
        ProductUiPublisher ui,
        Func<double> nearestHostileMetres,
        Func<WeatherExposure> weather,
        Func<string> weatherName,
        GameActors? actors = null,
        IEngineContext? engine = null,
        ProductStore? store = null,
        SaveIdentity? identity = null)
        : this(
            holdings,
            (player ?? throw new ArgumentNullException(nameof(player))).Vitals,
            () => player.HeadSubmerged,
            () => player.AirwaysSubmerged,
            () => player.CollidersPending,
            () => player.RelocatedHomeOnContinue,
            () => player.Sprinting,
            conditions,
            ui,
            nearestHostileMetres,
            weather,
            weatherName,
            actors,
            engine,
            store,
            identity)
    {
    }

    internal SurvivalModule(
        Holdings holdings,
        PlayerVitals vitals,
        Func<bool> headSubmerged,
        Func<bool> sprinting,
        WorldConditionsModule conditions,
        ProductUiPublisher ui,
        Func<double> nearestHostileMetres,
        Func<WeatherExposure> weather,
        Func<string> weatherName)
        : this(
            holdings,
            vitals,
            headSubmerged,
            headSubmerged,
            static () => false,
            static () => false,
            sprinting,
            conditions,
            ui,
            nearestHostileMetres,
            weather,
            weatherName,
            actors: null,
            engine: null,
            store: null,
            identity: null)
    {
    }

    private SurvivalModule(
        Holdings holdings,
        PlayerVitals vitals,
        Func<bool> headSubmerged,
        Func<bool> airwaysSubmerged,
        Func<bool> collidersPending,
        Func<bool> relocatedHomeOnContinue,
        Func<bool> sprinting,
        WorldConditionsModule conditions,
        ProductUiPublisher ui,
        Func<double> nearestHostileMetres,
        Func<WeatherExposure> weather,
        Func<string> weatherName,
        GameActors? actors,
        IEngineContext? engine,
        ProductStore? store,
        SaveIdentity? identity)
    {
        this.holdings = holdings ?? throw new ArgumentNullException(nameof(holdings));
        this.vitals = vitals ?? throw new ArgumentNullException(nameof(vitals));
        this.headSubmerged = headSubmerged ?? throw new ArgumentNullException(nameof(headSubmerged));
        this.airwaysSubmerged = airwaysSubmerged ?? throw new ArgumentNullException(nameof(airwaysSubmerged));
        this.collidersPending = collidersPending ?? throw new ArgumentNullException(nameof(collidersPending));
        this.relocatedHomeOnContinue = relocatedHomeOnContinue ?? throw new ArgumentNullException(nameof(relocatedHomeOnContinue));
        this.sprinting = sprinting ?? throw new ArgumentNullException(nameof(sprinting));
        this.conditions = conditions ?? throw new ArgumentNullException(nameof(conditions));
        this.ui = ui ?? throw new ArgumentNullException(nameof(ui));
        this.nearestHostileMetres = nearestHostileMetres ?? throw new ArgumentNullException(nameof(nearestHostileMetres));
        this.weather = weather ?? throw new ArgumentNullException(nameof(weather));
        this.weatherName = weatherName ?? throw new ArgumentNullException(nameof(weatherName));
        this.actors = actors;
        lastSyncedDifficulty = conditions.Difficulty;

        if (actors is not null)
        {
            airway = new Airway(PlayerAirway.CreateRules(
                () => this.conditions.Difficulty,
                needsAir: (who, actor) => NeedsAirOverride?.Invoke(who, actor) ?? true,
                consequenceOf: (who, actor) => ConsequenceOverride?.Invoke(who, actor) ?? PlayerAirway.ConsequenceFor(this.conditions.Difficulty),
                mayAdvanceUnseen: (who, under) => MayAdvanceUnseenOverride is { } decide
                    ? decide(who, under)
                    : under ? AirRules.DefaultUnseenRefusal : null));

            if (engine is not null && store is not null && identity is SaveIdentity saveId)
            {
                airwaySlot = new ProductSaveSlot<PlayerAirwaySnapshot>(
                    engine, store, SaveManifest.PlayerAirway, new PlayerAirwayCodec(saveId));
            }

            actors.BindAirway(
                airway,
                PrepareAirwayRestore,
                onDrowningHurt: amount => pendingDrowningLost += amount,
                beforeClockStep: SyncBeforeClockStep);
        }
    }

    internal SurvivalState State => state;

    /// <summary>Shared <see cref="RustyWorlds.Moving.Airway"/> instance when bound to <see cref="GameActors"/> (#13244).</summary>
    internal Airway? Airway => airway;

    /// <summary>Optional dynamic check controlling whether an actor needs air (e.g. water-breathing, #13244).</summary>
    internal Func<ActorId, Actor, bool>? NeedsAirOverride { get; set; }

    /// <summary>Optional runtime drowning consequence override (switches without touching <see cref="InWater"/>, #13244).</summary>
    internal Func<ActorId, Actor, AirConsequence>? ConsequenceOverride { get; set; }

    /// <summary>Optional rule overriding whether unseen time advance is allowed while submerged (#13244).</summary>
    internal Func<ActorId, bool, string?>? MayAdvanceUnseenOverride { get; set; }

    /// <summary>When <see langword="true"/>, <see cref="ExpeditionAutosave"/> schedules periodic and teardown saves instead of standalone timers.</summary>
    internal bool AutosaveManaged { get; set; }

    /// <summary>Warmth (chill mitigation) and waterproofing (wetting mitigation) from equipped gear (0..0.75, #11804).</summary>
    internal double GearWarmth { get; set; }
    internal double GearWaterproof { get; set; }

    /// <summary>Reads the player's authoritative oxygen supply from <see cref="Airway"/>, or null if unbound (#13244).</summary>
    internal AirRead? ReadAir()
    {
        if (airway is null || actors is null || !actors.Started) return null;
        if (!actors.Roster.TryGet(actors.Player, out Actor? actor)) return null;
        return airway.Read(actors.Player, actor);
    }

    /// <summary>Synchronizes an already-depleted player after runtime drowning policy or needs-air changes (#13244).</summary>
    internal void SyncAirwayPolicy()
    {
        if (airway is null || actors is null || !actors.Started) return;
        if (!actors.Roster.TryGet(actors.Player, out Actor? actor)) return;

        // If switching between Normal and Harsh gradual cadences while already drowning, retire the old cadence first.
        AirConsequence active = ConsequenceOverride?.Invoke(actors.Player, actor) ?? PlayerAirway.ConsequenceFor(conditions.Difficulty);
        if (active.Kind == AirConsequenceKind.Gradual
            && active.DrowningEffect is EffectKind desired
            && actor.TryGet(out Condition? condition))
        {
            actors.Bodies.EndAll(
                actors.Player,
                effect => PlayerAirway.IsKnownEffectSame(effect.Kind.Same) && effect.Kind != desired,
                Ending.Replaced);
        }

        airway.SyncPolicy(actors.Player, actor, actors.Bodies, actors.Harm);
        lastSyncedDifficulty = conditions.Difficulty;
    }

    /// <summary>Captures the current persistable airway snapshot (<see cref="AirwayState"/> + player <see cref="ConditionState"/>, #13244).</summary>
    internal PlayerAirwaySnapshot CaptureAirwaySnapshot()
    {
        if (airway is null || actors is null || !actors.Started)
            return PlayerAirwaySnapshot.Empty;
        return new PlayerAirwaySnapshot(
            actors.BodyClock.Now,
            PlayerAirway.Canonicalize(airway.Capture()),
            actors.CapturePlayerCondition());
    }

    public void Start()
    {
        holdings.Start();
        state = holdings.RestoredSurvival;
        if (ReadAir() is AirRead air)
        {
            state = state with { Breath = air.Current, DrownProgress = 0d };
            holdings.SyncSurvival(state);
        }

        lastSyncedDifficulty = conditions.Difficulty;
        lastHealth = vitals.State.Health;
        pendingDrowningLost = 0d;
        Publish();
    }

    public void Update(ProductStep step)
    {
        int health = vitals.State.Health;
        if (lastHealth <= 0 && health > 0)
        {
            state = SurvivalRules.Respawned(state);
            harm.ClearActiveEpisode();
            pendingDrowningLost = 0d;
            actors?.ResetPlayerAir(SurvivalRules.MaximumBreathSeconds);
        }

        bool airwayHurtThisUpdate = pendingDrowningLost > 0d;
        if (airwayHurtThisUpdate)
        {
            lost += (long)Math.Max(1d, Math.Round(pendingDrowningLost));
            pendingDrowningLost = 0d;
            harm.RecordHit(SurvivalHarm.Drowning);
        }

        WeatherExposure raw = weather();
        WeatherExposure exposure = raw with
        {
            Wetting = raw.Wetting * (1d - Math.Clamp(GearWaterproof, 0d, EquipmentTotals.MaximumWeatherProtection)),
            Chill = raw.Chill * (1d - Math.Clamp(GearWarmth, 0d, EquipmentTotals.MaximumWeatherProtection)),
        };
        bool submergedNow = airway is not null && actors is { Started: true }
            ? airway.IsSubmerged(actors.Player) || headSubmerged()
            : headSubmerged();
        SurvivalStep next = SurvivalRules.Advance(
            state,
            new SurvivalFacts(
                health,
                vitals.MaximumHealth,
                submergedNow,
                sprinting(),
                Hurt: health < lastHealth || airwayHurtThisUpdate,
                Weather: exposure,
                ExternalAirway: airway is not null && actors is { Started: true }),
            conditions.Difficulty,
            step.ElapsedSeconds);
        state = next.State;
        if (ReadAir() is AirRead air)
        {
            state = state with { Breath = air.Current, DrownProgress = 0d };
        }

        holdings.SyncSurvival(state);
        harm.ObserveRecovery(state, exposure);
        if (next.Regained > 0)
        {
            vitals.Heal(next.Regained);
            regained += next.Regained;
        }

        if (next.Lost > 0)
        {
            vitals.TakeHit(next.Lost, next.Cause.ToString());
            lost += next.Lost;
            harm.RecordHit(next.Cause);
        }

        lastHealth = vitals.State.Health;
        Publish();
        if (AutosaveManaged) return;

        if (lastSaveStep == long.MinValue)
        {
            lastSaveStep = step.Step - SaveOffsetSteps;
        }
        else if (step.Step - lastSaveStep >= SaveIntervalSteps)
        {
            SaveNow();
            lastSaveStep = step.Step;
        }
    }

    /// <summary>A fresh session starts fed and breathing, as a fresh player does.</summary>
    public void Restart()
    {
        state = SurvivalState.Fresh;
        actors?.ResetPlayerAir(SurvivalRules.MaximumBreathSeconds);
        holdings.SyncSurvival(state);
        harm.Reset();
        pendingDrowningLost = 0d;
        lastHealth = vitals.State.Health;
        Publish();
    }

    public void Dispose()
    {
        if (!AutosaveManaged) SaveNow();
    }

    /// <summary>Saves survival tracks with holdings and persists <see cref="SaveManifest.PlayerAirway"/> (#12510, #13244).</summary>
    internal bool SaveNow()
    {
        if (ReadAir() is AirRead air)
        {
            state = state with { Breath = air.Current, DrownProgress = 0d };
        }

        holdings.SyncSurvival(state);
        bool ok = holdings.SaveIfUnsaved();
        if (airwaySlot is not null && actors is { Started: true })
        {
            ok &= airwaySlot.Save(CaptureAirwaySnapshot());
        }

        return ok;
    }

    /// <summary>How many rests have been refused, so a caller can tell a refusal from its answer.</summary>
    internal long RestsRefused { get; private set; }

    /// <summary>
    /// Whether unseen time advance (rest, sleep, camp) is refused because the player's airways are submerged (#13244).
    /// Delegates to shared <see cref="Airway.RefusesUnseen"/> when bound.
    /// </summary>
    internal string? RefusesUnseen()
    {
        if (airway is not null && actors is { Started: true })
        {
            Actor? actor = actors.Roster.TryGet(actors.Player, out Actor? found) ? found : null;
            return airway.RefusesUnseen(actors.Player, actor);
        }

        return airwaysSubmerged() ? AirRules.DefaultUnseenRefusal : null;
    }

    /// <summary>
    /// Explains why resting is currently unavailable, or null when the player can sleep until morning (#11783 R11783-5, #13244).
    /// Shares the exact same rules as <see cref="Rest"/>.
    /// </summary>
    internal string? RestRefusal()
    {
        if (vitals.IsDown) return "Cannot rest while defeated";
        if (RefusesUnseen() is string underWater) return underWater;
        if (!conditions.IsNight) return "Can only rest at night";
        double nearest = nearestHostileMetres();
        if (nearest < SurvivalRules.RestSafetyMetres)
            return string.Create(CultureInfo.InvariantCulture, $"Hostile creature {nearest:F0} m away");
        return null;
    }

    /// <summary>Non-mutating eligibility check shared by <see cref="Rest"/> and hotbar/action previews (#12729 R12729-6, #13244).</summary>
    internal string? WouldRefuseRest()
    {
        if (vitals.IsDown)
            return "rest refused: the player is down";
        if (RefusesUnseen() is string underWater)
            return underWater;
        if (!conditions.IsNight)
            return "rest refused: it is not night";
        double nearest = nearestHostileMetres();
        if (nearest < SurvivalRules.RestSafetyMetres)
            return string.Create(CultureInfo.InvariantCulture, $"rest refused: a hostile creature is {nearest:F0} m away");
        return null;
    }

    /// <summary>
    /// Sleeps until morning: only at night, only when not submerged under water, only when no awake hostile
    /// creature is near, and never while defeated. The night passes at once; health comes back while there is food to pay for it.
    /// </summary>
    /// <param name="meal">Food eaten from what is carried as hunger comes during the night, if any.</param>
    internal string Rest(Func<SurvivalState, SurvivalState>? meal = null)
    {
        if (WouldRefuseRest() is string why)
        {
            return RefuseRest(why);
        }

        double seconds = Sky.WorldClock.SecondsUntil(conditions.Time.DayFraction, Sky.WorldClock.WakingFraction);
        return Sleep(seconds, meal);
    }

    /// <summary>A rest of a set length at any hour (a daytime halt on a journey), with the same safety and underwater rules as sleeping.</summary>
    internal string RestFor(double seconds, Func<SurvivalState, SurvivalState>? meal = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        if (vitals.IsDown) return RefuseRest("rest refused: the player is down");
        if (RefusesUnseen() is string underWater) return RefuseRest(underWater);
        double nearest = nearestHostileMetres();
        if (nearest < SurvivalRules.RestSafetyMetres)
            return RefuseRest(string.Create(CultureInfo.InvariantCulture, $"rest refused: a hostile creature is {nearest:F0} m away"));
        return Sleep(seconds, meal);
    }

    /// <summary>
    /// Time spent marching on the map: the ordinary rules applied over those seconds, so the journey
    /// costs food, carried food is eaten as hunger comes, and an empty stomach hurts. Hard weather
    /// makes it hungrier by <paramref name="hungerFactor"/>.
    /// </summary>
    internal void Journey(double seconds, Func<SurvivalState, SurvivalState>? meal = null, double hungerFactor = 1d)
    {
        if (seconds <= 0) return;
        Apply(SurvivalRules.March(state, vitals.State.Health, vitals.MaximumHealth, conditions.Difficulty, seconds, meal, hungerFactor));
        Publish();
    }

    /// <summary>Game hours of every rest or sleep as it happens, so the expedition's fatigue recovers whichever way it rested (#9553).</summary>
    internal event Action<double>? Slept;

    private string Sleep(double seconds, Func<SurvivalState, SurvivalState>? meal)
    {
        SurvivalStep rested = SurvivalRules.Rest(state, vitals.State.Health, vitals.MaximumHealth, conditions.Difficulty, seconds, meal);
        Apply(rested);
        conditions.Pass(seconds);
        SaveNow();
        Publish();
        Slept?.Invoke(seconds / Sky.WorldClock.DaySeconds * 24d);
        return string.Create(CultureInfo.InvariantCulture,
            $"slept {seconds / Sky.WorldClock.DaySeconds * 24d:F1} hours: regained {rested.Regained}, food now {state.Satiety:F0}%");
    }

    private void Apply(SurvivalStep step)
    {
        state = step.State;
        holdings.SyncSurvival(state);
        harm.ObserveRecovery(state, weather());
        if (step.Regained > 0)
        {
            vitals.Heal(step.Regained);
            regained += step.Regained;
        }
        if (step.Lost > 0)
        {
            vitals.TakeHit(step.Lost, step.Cause.ToString());
            lost += step.Lost;
            harm.RecordHit(step.Cause);
        }
        lastHealth = vitals.State.Health;
    }

    private string RefuseRest(string reason)
    {
        RestsRefused++;
        return reason;
    }

    /// <summary>Eats something worth some nourishment.</summary>
    internal void Eat(double nourishment)
    {
        state = SurvivalRules.Eat(state, nourishment);
        holdings.SyncSurvival(state);
        harm.ObserveRecovery(state, weather());
        Publish();
    }

    /// <summary>Sets the tracks directly, for a live check of hunger and drowning.</summary>
    internal string Set(double satiety, double breath)
    {
        if (!double.IsFinite(satiety) || satiety is < 0d or > SurvivalRules.MaximumSatiety
            || !double.IsFinite(breath) || breath is < 0d or > SurvivalRules.MaximumBreathSeconds)
        {
            return $"refused: satiety must be 0 to {SurvivalRules.MaximumSatiety} and breath 0 to {SurvivalRules.MaximumBreathSeconds}";
        }

        if (actors is { Started: true }
            && actors.Roster.TryGet(actors.Player, out Actor? actor)
            && actor.TryGet(out StatsComponent? stats)
            && stats.TryGetTrack(PlayerAirway.AirTrack, out Track? track))
        {
            double diff = breath - track.Current;
            if (Math.Abs(diff) > 1e-9d)
                actors.Bodies.Change(actors.Player, PlayerAirway.AirGauge, diff);
            breath = track.Current;
        }

        state = state with { Satiety = satiety, Breath = breath, DrownProgress = 0d };
        holdings.SyncSurvival(state);
        Publish();
        return Readout();
    }

    internal string Readout()
    {
        AirRead? air = ReadAir();
        string airwayInfo = air is AirRead a
            ? string.Create(CultureInfo.InvariantCulture, $"air={a.Current:F1}/{a.Maximum:F0} showing={a.Showing} depleted={a.Depleted} airwaySubmerged={a.Submerged}")
            : string.Create(CultureInfo.InvariantCulture, $"breath={state.Breath:F1}");
        string airwaySave = airwaySlot is not null
            ? $" airwayRestore={airwaySlot.RestoreOutcome} airwaySaves={airwaySlot.Saves}"
            : string.Empty;
        return string.Create(CultureInfo.InvariantCulture,
            $"survival satiety={state.Satiety:F1} {airwayInfo} wetness={state.Wetness:F2} chill={state.Chill:F2} weather={weather()} calm={state.SinceHurtSeconds:F1}s regained={regained} lost={lost} lastHarm={harm.LastHarm} difficulty={conditions.Difficulty} health={vitals.State.Health}/{vitals.MaximumHealth} submerged={headSubmerged()} {holdings.SaveReadout}{airwaySave}");
    }

    private (PlayerAirwaySnapshot? Snapshot, double FallbackAirSeconds) PrepareAirwayRestore()
    {
        holdings.Start();
        if (relocatedHomeOnContinue())
        {
            return (null, SurvivalRules.MaximumBreathSeconds);
        }

        if (airwaySlot?.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: PlayerAirwaySnapshot restored })
        {
            return (restored, holdings.RestoredSurvival.Breath);
        }

        return (null, holdings.RestoredSurvival.Breath);
    }

    private void SyncBeforeClockStep()
    {
        if (airway is null || actors is null || !actors.Started) return;

        // Only update submerged boundary while colliders are ready so loading ground never refills air or clears submersion.
        if (!collidersPending())
        {
            airway.SetSubmerged(actors.Player, airwaysSubmerged(), actors.Bodies, actors.Roster, actors.Harm);
        }

        if (conditions.Difficulty != lastSyncedDifficulty)
        {
            SyncAirwayPolicy();
        }
    }

    /// <summary>Publishes the tracks when what a player would read of them has changed.</summary>
    private void Publish()
    {
        WeatherExposure raw = weather();
        WeatherExposure exposure = raw with
        {
            Wetting = raw.Wetting * (1d - Math.Clamp(GearWaterproof, 0d, EquipmentTotals.MaximumWeatherProtection)),
            Chill = raw.Chill * (1d - Math.Clamp(GearWarmth, 0d, EquipmentTotals.MaximumWeatherProtection)),
        };

        double displayedBreath;
        double maxBreath;
        bool airShowing;
        if (ReadAir() is AirRead air)
        {
            displayedBreath = air.Depleted || air.Current <= 0d ? 0d : Math.Max(0.01d, Math.Round(air.Current, 2));
            maxBreath = air.Maximum;
            airShowing = air.Showing;
        }
        else
        {
            displayedBreath = state.Breath <= 0d ? 0d : Math.Max(0.01d, Math.Round(state.Breath, 2));
            maxBreath = SurvivalRules.MaximumBreathSeconds;
            airShowing = airwaysSubmerged() || headSubmerged() || state.Breath < SurvivalRules.MaximumBreathSeconds - 1e-6d;
        }

        SurvivalUiFacts facts = new(
            Math.Ceiling(state.Satiety),
            displayedBreath,
            maxBreath,
            harm.LastHarm == SurvivalHarm.None ? string.Empty : harm.LastHarm.ToString().ToLowerInvariant(),
            Math.Round(state.Wetness * UiPercent),
            Math.Round(state.Chill * UiPercent),
            weatherName(),
            exposure.Sheltered,
            exposure.Harm > 0d,
            RestRefusal() ?? string.Empty,
            harm.Sequence,
            airShowing);
        if (published != facts)
        {
            published = facts;
            ui.PublishSurvival(facts);
        }
    }
}
