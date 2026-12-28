using System.Globalization;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.World;

namespace CraftSurvive.Game.Modules.Survival;

/// <summary>
/// The one owner of the player's survival tracks: hunger and air. Each update it advances them by
/// <see cref="SurvivalRules"/> at the world's difficulty, gives back or takes away health through
/// the player's vitals, publishes the tracks to the UI and hands the latest tracks to
/// <see cref="Holdings"/> so hunger and eaten rations are always persisted together in one atomic
/// save (#12510). It notices a hurt by the health it did not take itself, and a respawn by the
/// vitals coming back from defeat.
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
    private readonly Func<bool> sprinting;
    private readonly WorldConditionsModule conditions;
    private readonly ProductUiPublisher ui;
    private readonly Func<double> nearestHostileMetres;
    private readonly Func<WeatherExposure> weather;
    private readonly Func<string> weatherName;
    private SurvivalState state = SurvivalState.Fresh;
    private int lastHealth = -1;
    private long lastSaveStep = long.MinValue;
    private SurvivalUiFacts? published;
    private SurvivalHarmTracker harm;
    private long regained;
    private long lost;

    internal SurvivalModule(
        Holdings holdings,
        PlayerController player,
        WorldConditionsModule conditions,
        ProductUiPublisher ui,
        Func<double> nearestHostileMetres,
        Func<WeatherExposure> weather,
        Func<string> weatherName)
        : this(
            holdings,
            (player ?? throw new ArgumentNullException(nameof(player))).Vitals,
            () => player.HeadSubmerged,
            () => player.Sprinting,
            conditions,
            ui,
            nearestHostileMetres,
            weather,
            weatherName)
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
    {
        this.holdings = holdings ?? throw new ArgumentNullException(nameof(holdings));
        this.vitals = vitals ?? throw new ArgumentNullException(nameof(vitals));
        this.headSubmerged = headSubmerged ?? throw new ArgumentNullException(nameof(headSubmerged));
        this.sprinting = sprinting ?? throw new ArgumentNullException(nameof(sprinting));
        this.conditions = conditions ?? throw new ArgumentNullException(nameof(conditions));
        this.ui = ui ?? throw new ArgumentNullException(nameof(ui));
        this.nearestHostileMetres = nearestHostileMetres ?? throw new ArgumentNullException(nameof(nearestHostileMetres));
        this.weather = weather ?? throw new ArgumentNullException(nameof(weather));
        this.weatherName = weatherName ?? throw new ArgumentNullException(nameof(weatherName));
    }

    internal SurvivalState State => state;

    /// <summary>When <see langword="true"/>, <see cref="ExpeditionAutosave"/> schedules periodic and teardown saves instead of standalone timers.</summary>
    internal bool AutosaveManaged { get; set; }

    /// <summary>Warmth (chill mitigation) and waterproofing (wetting mitigation) from equipped gear (0..0.75, #11804).</summary>
    internal double GearWarmth { get; set; }
    internal double GearWaterproof { get; set; }

    public void Start()
    {
        holdings.Start();
        state = holdings.RestoredSurvival;
        lastHealth = vitals.State.Health;
        Publish();
    }

    public void Update(ProductStep step)
    {
        int health = vitals.State.Health;
        if (lastHealth <= 0 && health > 0)
        {
            state = SurvivalRules.Respawned(state);
            harm.ClearActiveEpisode();
        }

        WeatherExposure raw = weather();
        WeatherExposure exposure = raw with
        {
            Wetting = raw.Wetting * (1d - Math.Clamp(GearWaterproof, 0d, EquipmentTotals.MaximumWeatherProtection)),
            Chill = raw.Chill * (1d - Math.Clamp(GearWarmth, 0d, EquipmentTotals.MaximumWeatherProtection)),
        };
        SurvivalStep next = SurvivalRules.Advance(
            state,
            new SurvivalFacts(health, vitals.MaximumHealth, headSubmerged(), sprinting(), Hurt: health < lastHealth, Weather: exposure),
            conditions.Difficulty,
            step.ElapsedSeconds);
        state = next.State;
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
            holdings.SaveIfUnsaved();
            lastSaveStep = step.Step;
        }
    }

    /// <summary>A fresh session starts fed and breathing, as a fresh player does.</summary>
    public void Restart()
    {
        state = SurvivalState.Fresh;
        holdings.SyncSurvival(state);
        harm.Reset();
        lastHealth = vitals.State.Health;
        Publish();
    }

    public void Dispose()
    {
        if (!AutosaveManaged) SaveNow();
    }

    /// <summary>Saves survival tracks together with pack, worn gear and sled cargo in one atomic write (#12510).</summary>
    internal bool SaveNow()
    {
        holdings.SyncSurvival(state);
        return holdings.SaveIfUnsaved();
    }

    /// <summary>How many rests have been refused, so a caller can tell a refusal from its answer.</summary>
    internal long RestsRefused { get; private set; }

    /// <summary>
    /// Explains why resting is currently unavailable, or null when the player can sleep until morning (#11783 R11783-5).
    /// Shares the exact same rules as <see cref="Rest"/>.
    /// </summary>
    internal string? RestRefusal()
    {
        if (vitals.IsDown) return "Cannot rest while defeated";
        if (!conditions.IsNight) return "Can only rest at night";
        double nearest = nearestHostileMetres();
        if (nearest < SurvivalRules.RestSafetyMetres)
            return string.Create(CultureInfo.InvariantCulture, $"Hostile creature {nearest:F0} m away");
        return null;
    }

    /// <summary>Non-mutating eligibility check shared by <see cref="Rest"/> and hotbar/action previews (#12729 R12729-6).</summary>
    internal string? WouldRefuseRest()
    {
        if (vitals.IsDown)
            return "rest refused: the player is down";
        if (!conditions.IsNight)
            return "rest refused: it is not night";
        double nearest = nearestHostileMetres();
        if (nearest < SurvivalRules.RestSafetyMetres)
            return string.Create(CultureInfo.InvariantCulture, $"rest refused: a hostile creature is {nearest:F0} m away");
        return null;
    }

    /// <summary>
    /// Sleeps until morning: only at night, only when no awake hostile creature is near, and never
    /// while defeated. The night passes at once; health comes back while there is food to pay for it.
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

    /// <summary>A rest of a set length at any hour (a daytime halt on a journey), with the same safety rule as sleeping.</summary>
    internal string RestFor(double seconds, Func<SurvivalState, SurvivalState>? meal = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        if (vitals.IsDown) return RefuseRest("rest refused: the player is down");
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
        holdings.SaveIfUnsaved();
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

        state = state with { Satiety = satiety, Breath = breath };
        holdings.SyncSurvival(state);
        Publish();
        return Readout();
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"survival satiety={state.Satiety:F1} breath={state.Breath:F1} wetness={state.Wetness:F2} chill={state.Chill:F2} weather={weather()} calm={state.SinceHurtSeconds:F1}s regained={regained} lost={lost} lastHarm={harm.LastHarm} difficulty={conditions.Difficulty} health={vitals.State.Health}/{vitals.MaximumHealth} submerged={headSubmerged()} {holdings.SaveReadout}");

    /// <summary>Publishes the tracks when what a player would read of them has changed.</summary>
    private void Publish()
    {
        WeatherExposure raw = weather();
        WeatherExposure exposure = raw with
        {
            Wetting = raw.Wetting * (1d - Math.Clamp(GearWaterproof, 0d, EquipmentTotals.MaximumWeatherProtection)),
            Chill = raw.Chill * (1d - Math.Clamp(GearWarmth, 0d, EquipmentTotals.MaximumWeatherProtection)),
        };
        SurvivalUiFacts facts = new(
            Math.Ceiling(state.Satiety),
            Math.Ceiling(state.Breath),
            SurvivalRules.MaximumBreathSeconds,
            harm.LastHarm == SurvivalHarm.None ? string.Empty : harm.LastHarm.ToString().ToLowerInvariant(),
            Math.Round(state.Wetness * UiPercent),
            Math.Round(state.Chill * UiPercent),
            weatherName(),
            exposure.Sheltered,
            exposure.Harm > 0d,
            RestRefusal() ?? string.Empty,
            harm.Sequence);
        if (published != facts)
        {
            published = facts;
            ui.PublishSurvival(facts);
        }
    }
}
