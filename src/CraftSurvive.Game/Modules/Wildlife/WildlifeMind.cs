using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Creatures;
using RustyWorlds.Actors;
using RustyWorlds.Developing;

namespace CraftSurvive.Game.Modules.Wildlife;

/// <summary>Scored reactive stance choices for grazing wildlife herd members (#13246).</summary>
internal enum WildlifeAct
{
    Calm,
    Regroup,
    Look,
    Warn,
    Flee,
    TakeToWater,
    StandGround,
    Charge,
    Hunker,
    Shelter,
}

/// <summary>One scored choice for a grazing herd animal (#13246).</summary>
internal sealed record WildlifeChoice(string Name, Weighs<WildlifeMoment> Weighs, WildlifeAct Act) : Choice<WildlifeMoment>(Name, Weighs);

/// <summary>Read-only facts evaluated by a grazing wildlife member's <see cref="Chooser{T}"/> (#13246).</summary>
internal readonly record struct WildlifeMoment(
    Wariness Stage,
    WildlifeActivity Activity,
    PressedResponse KindPressed,
    PressedResponse EffectiveResponse,
    bool Young,
    bool HurtBreak,
    bool HasWater,
    bool ToWater,
    bool Struck,
    float PlayerDistance,
    float NoticeMetres,
    float ActMetres);

/// <summary>
/// Per-animal <see cref="Chooser{T}"/> and <see cref="ChoosingMind{T}"/> attached to awake grazing wildlife actors (#13246).
/// Keeps surface wildlife readable, non-gory, and faithful to settled <see cref="WildlifeRules"/> while exposing scored
/// reasons, impossibilities, saved per-actor <see cref="Dice"/>, and Developer Tools <see cref="IExplains"/> output.
/// </summary>
internal sealed class WildlifeMind : IMindPersistence
{
    private const float PeriodicLookSeconds = 0.35f;
    private const float HerdAnswersSeconds = 0.20f;
    private const float CommitmentClearly = 1.25f;
    private const float DeterministicNearly = 1f;

    private const float CalmWorth = 50f;
    private const float RegroupWorth = 55f;
    private const float LookWorth = 60f;
    private const float WarnWorth = 70f;
    private const float RespondBaseWorth = 80f;
    private const float HurtFleeWorth = 95f;
    private const float ShelterWorth = 85f;
    private const float WaterBonus = 10f;
    private const float StruckBonus = 15f;

    private static readonly ChooserValues HerdValues = new()
    {
        Nearly = DeterministicNearly,
        Clearly = CommitmentClearly,
        Every = PeriodicLookSeconds,
        Answers = HerdAnswersSeconds,
    };

    internal static readonly IReadOnlyList<WildlifeChoice> All =
    [
        new("calm", static (in WildlifeMoment m) =>
            m.Stage != Wariness.Calm
                ? Worth.Cannot("wary of nearby threat")
                : Worth.Of(CalmWorth, $"follows herd {m.Activity.ToString().ToLowerInvariant()}"),
            WildlifeAct.Calm),

        new("regroup", static (in WildlifeMoment m) =>
            m.Stage != Wariness.Regroup
                ? Worth.Cannot("not regrouping")
                : Worth.Of(RegroupWorth, "rejoins herd after scare"),
            WildlifeAct.Regroup),

        new("look", static (in WildlifeMoment m) =>
            m.Stage != Wariness.Look
                ? Worth.Cannot(m.Stage < Wariness.Look ? "player beyond notice distance" : "already escalated past looking")
                : Worth.Of(LookWorth, "noticed player within notice distance"),
            WildlifeAct.Look),

        new("warn", static (in WildlifeMoment m) =>
            m.Stage != Wariness.Warn
                ? Worth.Cannot(m.Stage < Wariness.Warn ? "not pressed past act distance" : "already responding")
                : Worth.Of(WarnWorth, "player inside act distance; warns"),
            WildlifeAct.Warn),

        new("shelter", static (in WildlifeMoment m) =>
            m.Stage != Wariness.Respond ? Worth.Cannot("not pressed")
            : !m.Young ? Worth.Cannot("adult animal")
            : m.EffectiveResponse is PressedResponse.Flee or PressedResponse.TakeToWater ? Worth.Cannot("herd is bolting")
            : Worth.Of(ShelterWorth, "young shelters behind nearest adult"),
            WildlifeAct.Shelter),

        new("flee", static (in WildlifeMoment m) =>
            m.Stage != Wariness.Respond ? Worth.Cannot("not pressed")
            : m.EffectiveResponse != PressedResponse.Flee && !(m.EffectiveResponse == PressedResponse.TakeToWater && !m.HasWater)
                ? Worth.Cannot(m.KindPressed is PressedResponse.Stand or PressedResponse.DisplayCharge ? "not hurt enough to break" : "uses another response")
            : Worth.Of(m.HurtBreak ? HurtFleeWorth : RespondBaseWorth, m.HurtBreak ? "badly hurt and breaks to flee" : "pressed; flees from player")
                .And(m.Struck ? StruckBonus : 0f, "struck directly"),
            WildlifeAct.Flee),

        new("take to water", static (in WildlifeMoment m) =>
            m.Stage != Wariness.Respond ? Worth.Cannot("not pressed")
            : m.EffectiveResponse != PressedResponse.TakeToWater ? Worth.Cannot("kind does not dive for cover")
            : !m.HasWater ? Worth.Cannot("no water in range")
            : Worth.Of(RespondBaseWorth, "pressed; slips into water")
                .And(m.ToWater ? WaterBonus : 0f, "committed to the shore"),
            WildlifeAct.TakeToWater),

        new("stand ground", static (in WildlifeMoment m) =>
            m.Stage != Wariness.Respond ? Worth.Cannot("not pressed")
            : m.Young ? Worth.Cannot("young shelters instead")
            : m.EffectiveResponse != PressedResponse.Stand ? Worth.Cannot(m.HurtBreak ? "too badly hurt to stand" : "kind does not stand ground")
            : Worth.Of(RespondBaseWorth, "pressed; stands and defends"),
            WildlifeAct.StandGround),

        new("charge", static (in WildlifeMoment m) =>
            m.Stage != Wariness.Respond ? Worth.Cannot("not pressed")
            : m.Young ? Worth.Cannot("young shelters instead")
            : m.EffectiveResponse != PressedResponse.DisplayCharge ? Worth.Cannot(m.HurtBreak ? "too badly hurt to charge" : "kind does not display-charge")
            : Worth.Of(RespondBaseWorth, "pressed; short warning charge"),
            WildlifeAct.Charge),

        new("hunker", static (in WildlifeMoment m) =>
            m.Stage != Wariness.Respond ? Worth.Cannot("not pressed")
            : m.Young ? Worth.Cannot("young shelters instead")
            : m.EffectiveResponse != PressedResponse.Hunker ? Worth.Cannot("kind does not hunker")
            : Worth.Of(RespondBaseWorth, "pressed; hunkers in armour"),
            WildlifeAct.Hunker),
    ];

    private readonly record struct WildlifePersistenceMark(
        bool HasSavedState,
        uint DiceState,
        string? ChosenName,
        int SeesCount);

    private readonly uint initialDiceSeed;
    private readonly Dice dice;
    private readonly Chooser<WildlifeMoment> chooser;
    private readonly ChoosingMind<WildlifeMoment> choosingMind;
    private readonly WildlifeActorMind actorMind;
    private WildlifeMoment currentMoment;
    private Vector3 currentGoal;
    private Wish currentWish;
    private bool initialized;
    private Wariness lastStage;
    private PressedResponse lastResponse;
    private WildlifePersistenceMark lastRecordedMark;

    internal WildlifeMind(uint diceSeed)
    {
        initialDiceSeed = diceSeed == 0u ? 1u : diceSeed;
        dice = new Dice(initialDiceSeed);
        chooser = new Chooser<WildlifeMoment>(All, HerdValues, dice);
        choosingMind = new ChoosingMind<WildlifeMoment>(chooser, _ => currentMoment, BuildWish);
        actorMind = new WildlifeActorMind(this);
        lastRecordedMark = CurrentPersistenceMark();
    }

    internal Dice Dice => dice;

    internal Chooser<WildlifeMoment> Chooser => chooser;

    internal ChoosingMind<WildlifeMoment> ChoosingMind => choosingMind;

    /// <summary>Non-double-stepping <see cref="IMind"/>/<see cref="IExplains"/> part attached onto the wildlife actor.</summary>
    internal IMind ActorMind => actorMind;

    internal Wish CurrentWish => currentWish;

    internal WildlifeAct ChosenAct => chooser.Chosen is WildlifeChoice c ? c.Act : WildlifeAct.Calm;

    /// <summary>Whether the actor holds non-default dice or choice state worth persisting.</summary>
    internal bool HasNonDefaultState => CurrentPersistenceMark().HasSavedState;

    /// <summary>
    /// Returns whether any persisted wildlife mind state (dice roll, chosen stance, pending alarm reaction timers,
    /// or clearing a previously saved non-default stance back to calm) changed since the previous check (#13246 R13246-2).
    /// </summary>
    internal bool ConsumePersistenceChange()
    {
        WildlifePersistenceMark now = CurrentPersistenceMark();
        bool dirty = now != lastRecordedMark && (lastRecordedMark.HasSavedState || now.HasSavedState);
        lastRecordedMark = now;
        return dirty;
    }

    private WildlifePersistenceMark CurrentPersistenceMark()
    {
        int seesCount = chooser.State.Sees.Count;
        string? chosenName = chooser.Chosen?.Name;
        bool hasSaved = dice.State != initialDiceSeed
            || ChosenAct != WildlifeAct.Calm
            || seesCount > 0;
        return new WildlifePersistenceMark(hasSaved, dice.State, chosenName, seesCount);
    }

    /// <summary>Updates the member's <see cref="Chooser{T}"/> from the latest herd facts and elapsed seconds.</summary>
    internal void Update(in WildlifeMoment moment, Vector3 goalFeet, float seconds)
    {
        currentMoment = moment;
        currentGoal = goalFeet;
        if (!initialized)
        {
            initialized = true;
            lastStage = moment.Stage;
            lastResponse = moment.EffectiveResponse;
            chooser.Happens();
        }
        else if (moment.Struck || moment.Stage != lastStage || moment.EffectiveResponse != lastResponse)
        {
            lastStage = moment.Stage;
            lastResponse = moment.EffectiveResponse;
            chooser.Happens();
        }

        chooser.Step(seconds, moment, static m => m);
        currentWish = chooser.Chosen is Choice<WildlifeMoment> chosen ? BuildWish(chosen, null!) : default;
    }

    private sealed class WildlifeActorMind(WildlifeMind owner) : IMind, IExplains
    {
        public Wish Choose(Knowing knowing) => owner.CurrentWish;
        public void Told(in News news) => owner.ChoosingMind.Told(in news);
        public void Explain(Inspected of) => owner.ChoosingMind.Explain(of);
    }

    /// <summary>Signals an external herd alarm/loud sound with reaction delay (<see cref="Chooser{T}.Sees"/>).</summary>
    internal void NotifyAlarmHeard() => chooser.Sees();

    public MindSave? CaptureMindSave()
    {
        if (!HasNonDefaultState)
            return null;
        ChoosingState state = chooser.State;
        return new MindSave(
            DiceState: dice.State,
            Chosen: state.Chosen,
            ForSeconds: Math.Max(0d, state.For),
            LooksInSeconds: state.LooksIn is double looksIn ? Math.Max(0d, looksIn) : null,
            SeesSeconds: state.Sees.Count == 0 ? [] : [.. state.Sees.Select(static t => Math.Max(0d, t))]);
    }

    internal void RestoreMindSave(MindSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        dice.State = saved.DiceState;
        chooser.State = new ChoosingState(saved.Chosen, saved.ForSeconds, saved.LooksInSeconds, saved.SeesSeconds);
        initialized = true;
        lastRecordedMark = CurrentPersistenceMark() with { HasSavedState = true };
    }

    internal void ExplainDetails(Inspected of, WildlifeHerd herd, WildlifeMember member)
    {
        ArgumentNullException.ThrowIfNull(of);
        of.Add(About.Does, string.Create(CultureInfo.InvariantCulture,
            $"{(chooser.Chosen?.Name ?? "calm")} (stage={member.Stage}, activity={herd.Activity}, clip={member.Clip})"));
        of.Add(About.Senses, string.Create(CultureInfo.InvariantCulture,
            $"playerDist={(double.IsFinite(member.PlayerDistance) ? member.PlayerDistance.ToString("0.0", CultureInfo.InvariantCulture) + "m" : "unseen")} alarm={herd.Alarm} hp={member.HealthLeft:P0} dice=0x{dice.State:X8}"));
    }

    private Wish BuildWish(Choice<WildlifeMoment> chosen, Knowing knowing)
    {
        WildlifeAct act = chosen is WildlifeChoice c ? c.Act : WildlifeAct.Calm;
        return act switch
        {
            WildlifeAct.Flee => new Wish(Way.From, Toward: currentGoal, Pace: 1f, Do: "flee"),
            WildlifeAct.TakeToWater => new Wish(Way.To, Toward: currentGoal, Pace: 1f, Do: "take to water"),
            WildlifeAct.Charge => new Wish(Way.To, Toward: currentGoal, Pace: 1f, Do: "charge"),
            WildlifeAct.StandGround => new Wish(Way.Stay, Pace: 0f, Do: "stand ground"),
            WildlifeAct.Hunker => new Wish(Way.Stay, Pace: 0f, Do: "hunker"),
            WildlifeAct.Shelter => new Wish(Way.To, Toward: currentGoal, Pace: 1f, Do: "shelter"),
            WildlifeAct.Warn => new Wish(Way.Stay, Pace: 0f, Do: "warn"),
            WildlifeAct.Look => new Wish(Way.Stay, Pace: 0f, Do: "look"),
            WildlifeAct.Regroup => new Wish(Way.To, Toward: currentGoal, Pace: 0.7f, Do: "regroup"),
            _ => new Wish(Way.To, Toward: currentGoal, Pace: 0.5f, Do: currentMoment.Activity.ToString().ToLowerInvariant()),
        };
    }
}
