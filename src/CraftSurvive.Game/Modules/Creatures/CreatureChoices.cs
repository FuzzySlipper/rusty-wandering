using CraftSurvive.Game.Modules.Wildlife;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>Tactical acts scored by <see cref="Chooser{T}"/> for a hunting creature (#13246).</summary>
internal enum CreatureAct
{
    Rest,
    Idle,
    Search,
    Tend,
    Display,
    Strike,
    Flank,
    HoldRing,
    StepBack,
    Pursue,
    Flee,
}

/// <summary>One scored tactical choice on a creature's list (<c>docs/minds-in-code.md</c>, #13246).</summary>
internal sealed record CreatureChoice(string Name, Weighs<CreatureMoment> Weighs, CreatureAct Act) : Choice<CreatureMoment>(Name, Weighs);

/// <summary>
/// Read-only view of what a creature knows at one look moment — zero allocation, plain values only (#13246).
/// Physical reach/turn eligibility comes from live geometry; quarry body reactions come strictly from reaction-delayed <see cref="Seen"/>.
/// </summary>
internal readonly record struct CreatureMoment(
    bool Resting,
    bool Rests,
    bool WasCalm,
    bool Passive,
    bool QuarrySensed,
    bool InWakeRange,
    bool ClearLine,
    bool CanBeHit,
    bool InReach,
    bool CooledDown,
    bool HasPressureTurn,
    bool MeleeWaiting,
    bool Staggered,
    bool Biting,
    bool OffFloor,
    bool HasDedicatedDisplay,
    bool DisplayActive,
    bool Threatened,
    bool SearchingActive,
    bool HasErrand,
    bool IsTender,
    bool IsRooted,
    bool FixtureActive,
    bool IsFogFoe,
    bool CrawlerCanBite,
    bool CrawlerCanDrop,
    bool HasPackFlank,
    bool HasRingPlace,
    bool Agile,
    bool IsConstruct,
    bool GuardRoundAvailable,
    float Distance,
    float Reach,
    int BackOffCount,
    QuarryBody Seen,
    string? ErrandReason = null,
    string? DisplayReason = null,
    Heart Heart = Heart.Steady,
    bool SafeToRest = false)
{
    /// <summary>Whether the creature has an active quarry it is awake enough to engage.</summary>
    internal bool Engaged => !Passive && QuarrySensed && (!Resting || InWakeRange);

    /// <summary>Reason why combat acts cannot be chosen right now, or null if engaged.</summary>
    internal string? WhyNotEngaged =>
        Passive ? "passive room"
        : !QuarrySensed ? "no quarry"
        : Resting && !InWakeRange ? "outside wake range"
        : null;
}

/// <summary>
/// Per-kind tactical profile feeding <see cref="ChooserValues"/>, archetype traits, and optional
/// <see cref="CreatureCourageProfile"/> for <see cref="CreatureMind"/> (#13246, #13266).
/// Derived purely from <see cref="WildlifeKind"/> content and settled ecology rules (<c>docs/minds.md</c>).
/// </summary>
internal sealed record CreatureMindProfile(
    ChooserValues Values,
    ChooserValues QuarryValues,
    bool Agile,
    bool IsConstruct,
    CreatureCourageProfile? Courage = null)
{
    private const float PeriodicLookSeconds = 0.33f;
    private const float CommitmentClearly = 1.25f;
    private const float QuarryLookSeconds = 0.24f;
    private const float QuarryClearly = 1.25f;
    private const float AgileSpeedThreshold = 5.0f;

    private const float FixtureAnswersSeconds = 0f;
    private const float FogAnswersSeconds = 0.20f;
    private const float RuinAnswersSeconds = 0.22f;
    private const float PackAnswersSeconds = 0.25f;
    private const float AgileAnswersSeconds = 0.25f;
    private const float TenderAnswersSeconds = 0.25f;
    private const float HeavyAnswersSeconds = 0.35f;

    private const float FixtureNearly = 1.0f;
    private const float TenderNearly = 0.92f;
    private const float CombatNearly = 0.84f;
    private const float PackNearly = 0.82f;

    private static readonly ChooserValues SharedQuarryValues = new()
    {
        Nearly = 1f,
        Clearly = QuarryClearly,
        Every = QuarryLookSeconds,
        Answers = 0f,
    };

    /// <summary>Builds a kind's tactical profile from its authored <see cref="WildlifeKind"/> definition.</summary>
    internal static CreatureMindProfile For(WildlifeKind kind, bool isRuinConstruct)
    {
        ArgumentNullException.ThrowIfNull(kind);
        WildlifeHunt hunt = kind.Hunt ?? throw new InvalidDataException($"{kind.Id} has no hunt rules");

        if (hunt.Fixture is not null)
        {
            return new CreatureMindProfile(
                new ChooserValues { Nearly = FixtureNearly, Clearly = CommitmentClearly, Every = PeriodicLookSeconds, Answers = FixtureAnswersSeconds },
                SharedQuarryValues,
                Agile: false,
                IsConstruct: true);
        }

        if (hunt.Tends)
        {
            return new CreatureMindProfile(
                new ChooserValues { Nearly = TenderNearly, Clearly = CommitmentClearly, Every = PeriodicLookSeconds, Answers = TenderAnswersSeconds },
                SharedQuarryValues,
                Agile: false,
                IsConstruct: true);
        }

        if (hunt.Fog is not null)
        {
            return new CreatureMindProfile(
                new ChooserValues { Nearly = CombatNearly, Clearly = CommitmentClearly, Every = PeriodicLookSeconds, Answers = FogAnswersSeconds },
                SharedQuarryValues,
                Agile: false,
                IsConstruct: false);
        }

        bool heavy = kind.Body.SizeClass is WildlifeSizeClass.Huge or WildlifeSizeClass.Towering;
        bool agile = !heavy && (hunt.Pack is not null || kind.Speeds.Flee >= AgileSpeedThreshold);
        float answers = isRuinConstruct ? RuinAnswersSeconds
            : hunt.Pack is not null ? PackAnswersSeconds
            : agile ? AgileAnswersSeconds
            : HeavyAnswersSeconds;
        float nearly = hunt.Pack is not null ? PackNearly : CombatNearly;

        CreatureCourageProfile? courage = CreatureCourageProfile.For(kind, isRuinConstruct);
        return new CreatureMindProfile(
            new ChooserValues { Nearly = nearly, Clearly = CommitmentClearly, Every = PeriodicLookSeconds, Answers = answers },
            SharedQuarryValues,
            Agile: agile,
            IsConstruct: isRuinConstruct,
            Courage: courage);
    }
}

/// <summary>Shared scored choice lists for Wandering's creatures and cave-vs-ruin quarry selection (#13246).</summary>
internal static class CreatureChoices
{
    internal const string RestName = "rest";
    internal const string IdleName = "idle";
    internal const string SearchName = "search";
    internal const string TendName = "tend";
    internal const string DisplayName = "display";
    internal const string StrikeName = "strike";
    internal const string FlankName = "flank";
    internal const string HoldRingName = "hold ring";
    internal const string StepBackName = "step back";
    internal const string PursueName = "pursue";
    internal const string FleeName = "flee";

    private const float RestWorth = 50f;
    private const float IdleWorth = 50f;
    private const float SearchWorth = 55f;
    private const float TendWorth = 90f;
    private const float DisplayWorth = 95f;
    private const float FleeWorth = 110f;
    private const float StrikeBaseWorth = 75f;
    private const float StrikeOpenBonus = 25f;
    private const float StrikeAwayBonus = 20f;
    private const float StrikeGuardedPenalty = -12f;
    private const float StrikeWindupPenalty = -10f;
    private const float StrikeWaveringPenalty = -18f;
    private const float PackFlankWorth = 68f;
    private const float RingFlankWorth = 64f;
    private const float GuardRoundWorth = 62f;
    private const float GuardFlankBonus = 14f;
    private const float HoldRingWorth = 62f;
    private const float StepBackBaseWorth = 46f;
    private const float StepBackCooldownBonus = 16f;
    private const float StepBackRepeatPenalty = -14f;
    private const float StepBackRangeFactor = 1.6f;
    private const float WaveringStepBackBaseWorth = 48f;
    private const float WaveringStepBackCooldownBonus = 18f;
    private const float WaveringStepBackWindupBonus = 14f;
    private const float WaveringKeepOffFactor = 1.05f;
    private const int MaxBackOffsBeforeCommit = 2;
    private const float PursueBaseWorth = 52f;
    private const float PursueInReachAdjust = -10f;
    private const float PursueOutOfReachBonus = 8f;
    private const float PursueRetreatingBonus = 5f;
    private const float PursueWaveringPenalty = -10f;

    private const float FlankAtLeastSeconds = 0.55f;
    private const float HoldRingAtLeastSeconds = 0.30f;
    private const float StepBackAtLeastSeconds = 0.45f;
    private const float FleeAtLeastSeconds = 0.45f;

    private static readonly Worth PassiveRoom = Worth.Cannot("passive room");
    private static readonly Worth OnErrand = Worth.Cannot("on an errand");
    private static readonly Worth RootedFixture = Worth.Cannot("rooted fixture");
    private static readonly Worth BusyAct = Worth.Cannot("busy");
    private static readonly Worth HeartBroken = Worth.Cannot("heart is broken");

    /// <summary>Shared immutable choice list evaluated by every hunting creature's <see cref="Chooser{T}"/>.</summary>
    internal static readonly IReadOnlyList<CreatureChoice> All =
    [
        new(RestName, static (in CreatureMoment m) =>
            !m.Rests ? Worth.Cannot("its kind does not rest")
            : m.Passive ? PassiveRoom
            : m.HasErrand ? OnErrand
            : m.Heart == Heart.Broken
                ? m.SafeToRest ? Worth.Of(RestWorth, "heart is broken; catching breath in safety") : Worth.Cannot("still fleeing danger")
            : m.Engaged ? Worth.Cannot("senses a quarry")
            : m.SearchingActive ? Worth.Cannot("still searching")
            : Worth.Of(RestWorth, "nothing to hunt; lies at rest"),
            CreatureAct.Rest),

        new(IdleName, static (in CreatureMoment m) =>
            m.Rests && !m.Passive && !m.IsRooted ? Worth.Cannot("its kind lies at rest")
            : !m.Passive && m.HasErrand ? OnErrand
            : !m.Passive && m.IsRooted && m.FixtureActive ? Worth.Cannot("fixture hazard active")
            : !m.Passive && !m.IsRooted && m.Heart == Heart.Broken
                ? m.SafeToRest ? Worth.Of(IdleWorth, "heart is broken; keeping clear in safety") : Worth.Cannot("still fleeing danger")
            : !m.Passive && !m.IsRooted && m.Engaged ? Worth.Cannot("senses a quarry")
            : !m.Passive && !m.IsRooted && m.SearchingActive ? Worth.Cannot("still searching")
            : Worth.Of(IdleWorth, m.Passive ? "passive room" : m.IsRooted ? "fixture at rest" : "nothing to hunt"),
            CreatureAct.Idle),

        new(SearchName, static (in CreatureMoment m) =>
            m.Passive ? PassiveRoom
            : m.IsRooted ? RootedFixture
            : m.HasErrand ? OnErrand
            : m.Heart == Heart.Broken ? HeartBroken
            : m.QuarrySensed ? Worth.Cannot("knows where the quarry is")
            : m.Resting ? Worth.Cannot("resting undisturbed")
            : !m.SearchingActive ? Worth.Cannot("no search trail")
            : Worth.Of(SearchWorth, "lost sight of quarry; searches last seen spot"),
            CreatureAct.Search),

        new(TendName, static (in CreatureMoment m) =>
            !m.HasErrand && !(m.IsRooted && m.FixtureActive)
                ? Worth.Cannot("no errand or active hazard")
                : Worth.Of(TendWorth, m.ErrandReason ?? "fixture hazard active"),
            CreatureAct.Tend),

        new(FleeName, static (in CreatureMoment m) =>
            m.Passive ? PassiveRoom
            : m.IsRooted ? RootedFixture
            : m.Heart != Heart.Broken ? Worth.Cannot("heart is not broken")
            : m.SafeToRest ? Worth.Cannot("reached safety")
            : Worth.Of(FleeWorth, "heart is broken; flees"),
            CreatureAct.Flee) { AtLeast = FleeAtLeastSeconds },

        new(DisplayName, static (in CreatureMoment m) =>
            m.WhyNotEngaged is string notEngaged ? Worth.Cannot(notEngaged)
            : m.IsRooted ? RootedFixture
            : m.HasErrand ? OnErrand
            : m.Heart == Heart.Broken ? HeartBroken
            : m.Staggered ? Worth.Cannot("staggered")
            : m.Biting ? Worth.Cannot("mid-bite")
            : m.OffFloor ? Worth.Cannot("hanging or falling")
            : m.DisplayActive ? Worth.Of(DisplayWorth, m.DisplayReason ?? "finishing its threat display")
            : !m.Threatened && (m.Resting || m.HasDedicatedDisplay || !m.InReach)
                ? Worth.Of(DisplayWorth, "first sight of quarry; announces threat")
            : Worth.Cannot(m.Threatened ? "already displayed" : "quarry already within reach"),
            CreatureAct.Display),

        new(StrikeName, static (in CreatureMoment m) =>
            m.WhyNotEngaged is string notEngaged ? Worth.Cannot(notEngaged)
            : m.IsRooted ? RootedFixture
            : m.IsTender ? Worth.Cannot("tenders do not strike")
            : m.HasErrand ? OnErrand
            : m.Heart == Heart.Broken ? HeartBroken
            : m.Staggered ? Worth.Cannot("staggered")
            : m.DisplayActive ? Worth.Cannot("showing its display")
            : m.OffFloor ? Worth.Cannot("hanging or falling")
            : !m.ClearLine ? Worth.Cannot("no clear line")
            : !m.CanBeHit ? Worth.Cannot("quarry cannot be hit")
            : m.MeleeWaiting || !m.HasPressureTurn ? Worth.Cannot("waiting for its turn")
            : !m.CooledDown ? Worth.Cannot("cooling down")
            : !m.InReach && !m.CrawlerCanDrop ? Worth.Cannot("too far")
            : !m.CrawlerCanBite && !m.CrawlerCanDrop ? Worth.Cannot("not clinging in reach")
            : Worth.Of(StrikeBaseWorth, m.CrawlerCanDrop ? "overhead on ceiling; ready to drop" : "in reach and ready")
                .And(m.Seen.Arm == QuarryArm.Open ? StrikeOpenBonus : 0f, "quarry is open")
                .And(m.Seen.TurnedAway ? StrikeAwayBonus : 0f, "quarry is turned away")
                .And(m.Seen.Guarding ? StrikeGuardedPenalty : 0f, "quarry holds a guard")
                .And(m.Seen.Arm == QuarryArm.WindingUp ? StrikeWindupPenalty : 0f, "quarry is winding up")
                .And(m.Heart == Heart.Wavering ? StrikeWaveringPenalty : 0f, "heart is wavering"),
            CreatureAct.Strike),

        new(FlankName, static (in CreatureMoment m) =>
            m.WhyNotEngaged is string notEngaged ? Worth.Cannot(notEngaged)
            : m.IsRooted || m.IsTender || m.IsFogFoe ? Worth.Cannot("does not flank")
            : m.HasErrand ? OnErrand
            : m.Heart == Heart.Broken ? HeartBroken
            : m.DisplayActive || m.Biting || m.Staggered || m.OffFloor ? BusyAct
            : m.MeleeWaiting ? Worth.Cannot("waiting outside the melee circle")
            : m.HasPackFlank
                ? Worth.Of(PackFlankWorth, "pack flanks wide")
                    .And(m.Seen.Guarding ? GuardFlankBonus : 0f, "quarry guard covers front")
            : m.HasRingPlace && (!m.InReach || !m.CooledDown || m.Seen.Guarding)
                ? Worth.Of(RingFlankWorth, "takes its place round the quarry")
                    .And(m.Seen.Guarding ? GuardFlankBonus : 0f, "quarry guard covers front")
            : m.GuardRoundAvailable && m.Seen.Guarding
                ? Worth.Of(GuardRoundWorth, "circles round the quarry's guard")
            : Worth.Cannot("no flanking angle needed"),
            CreatureAct.Flank) { AtLeast = FlankAtLeastSeconds },

        new(HoldRingName, static (in CreatureMoment m) =>
            m.WhyNotEngaged is string notEngaged ? Worth.Cannot(notEngaged)
            : m.IsRooted || m.IsTender || m.HasErrand ? Worth.Cannot("not in melee circle")
            : m.Heart == Heart.Broken ? HeartBroken
            : !m.MeleeWaiting && m.HasPressureTurn ? Worth.Cannot("has the turn")
            : Worth.Of(HoldRingWorth, m.MeleeWaiting ? "waits outside the melee circle" : "waits for its turn to strike"),
            CreatureAct.HoldRing) { AtLeast = HoldRingAtLeastSeconds },

        new(StepBackName, static (in CreatureMoment m) =>
            m.WhyNotEngaged is string notEngaged ? Worth.Cannot(notEngaged)
            : m.IsRooted || m.IsTender || m.IsFogFoe || m.HasErrand ? Worth.Cannot("does not dart back")
            : m.Heart == Heart.Broken ? HeartBroken
            : m.IsConstruct ? Worth.Cannot("ruin remnant never yields ground")
            : m.DisplayActive || m.Biting || m.Staggered || m.OffFloor ? BusyAct
            : m.Heart == Heart.Wavering && m.CanBeHit && m.Distance <= m.Reach * WaveringKeepOffFactor
                && (!m.CooledDown || m.Seen.Arm == QuarryArm.WindingUp)
                ? Worth.Of(WaveringStepBackBaseWorth, "heart is wavering; keeps distance")
                    .And(!m.CooledDown ? WaveringStepBackCooldownBonus : 0f, "own bite is cooling down")
                    .And(m.Seen.Arm == QuarryArm.WindingUp ? WaveringStepBackWindupBonus : 0f, "quarry winds up a blow")
            : !m.Agile ? Worth.Cannot("too heavy to dart back")
            : m.Seen.Arm != QuarryArm.WindingUp ? Worth.Cannot("quarry is not winding up")
            : m.Distance > m.Reach * StepBackRangeFactor ? Worth.Cannot("already out of harm's way")
            : m.BackOffCount >= MaxBackOffsBeforeCommit ? Worth.Cannot("was already baited back; presses in")
            : Worth.Of(StepBackBaseWorth, "quarry winds up a blow")
                .And(m.BackOffCount > 0 ? StepBackRepeatPenalty * m.BackOffCount : 0f, "was fooled before")
                .And(!m.CooledDown ? StepBackCooldownBonus : 0f, "own bite is cooling down"),
            CreatureAct.StepBack) { AtLeast = StepBackAtLeastSeconds },

        new(PursueName, static (in CreatureMoment m) =>
            m.WhyNotEngaged is string notEngaged ? Worth.Cannot(notEngaged)
            : m.IsRooted ? RootedFixture
            : m.HasErrand ? OnErrand
            : m.Heart == Heart.Broken ? HeartBroken
            : Worth.Of(PursueBaseWorth, "closes on the quarry")
                .And(m.InReach ? PursueInReachAdjust : PursueOutOfReachBonus, m.InReach ? "already within reach" : "out of reach")
                .And(m.Seen.Feet == QuarryFeet.Retreating ? PursueRetreatingBonus : 0f, "quarry is retreating")
                .And(m.Heart == Heart.Wavering ? PursueWaveringPenalty : 0f, "heart is wavering"),
            CreatureAct.Pursue),
    ];
}

/// <summary>Whom a side-taking cave or ruin creature chooses to fight (#12610, #13246).</summary>
internal enum QuarryAct
{
    None,
    Player,
    Foe,
}

/// <summary>One quarry-target option scored by <see cref="Chooser{T}"/> (#13246).</summary>
internal sealed record QuarryChoiceOption(string Name, Weighs<QuarryMoment> Weighs, QuarryAct Target) : Choice<QuarryMoment>(Name, Weighs);

/// <summary>Read-only facts for scoring player vs hostile rival creature (#13246).</summary>
internal readonly record struct QuarryMoment(
    bool KnowsPlayer,
    float PlayerDistance,
    bool PlayerHurtIt,
    bool KnowsFoe,
    float FoeDistance,
    bool FoeHurtIt);

/// <summary>
/// Shared scored quarry choices for cave-vs-ruin ecology (<c>docs/minds.md</c>, "Whom he goes for", #13246).
/// Uses reciprocal distance scoring so <see cref="ChooserValues.Clearly"/> (1.25×) naturally yields ~2 m commitment
/// hysteresis while <see cref="Chooser{T}.Happens"/> + <see cref="HurtBonus"/> pivots immediately onto whoever struck last.
/// </summary>
internal static class QuarryChoices
{
    internal const string HuntPlayerName = "hunt player";
    internal const string FightRivalName = "fight rival";
    internal const string StandDownName = "stand down";

    private const float DistanceNumerator = 100f;
    private const float DistanceOffsetMetres = 4f;
    private const float HurtBonus = 80f;
    private const float StandDownWorth = 10f;

    internal static float DistanceWorth(float metres) => DistanceNumerator / (DistanceOffsetMetres + MathF.Max(0f, metres));

    internal static readonly IReadOnlyList<QuarryChoiceOption> All =
    [
        new(HuntPlayerName, static (in QuarryMoment m) =>
            !m.KnowsPlayer
                ? Worth.Cannot("does not sense the player")
                : Worth.Of(DistanceWorth(m.PlayerDistance), "player proximity")
                    .And(m.PlayerHurtIt ? HurtBonus : 0f, "the player struck it last"),
            QuarryAct.Player),

        new(FightRivalName, static (in QuarryMoment m) =>
            !m.KnowsFoe
                ? Worth.Cannot("no rival in sight or call")
                : Worth.Of(DistanceWorth(m.FoeDistance), "rival proximity")
                    .And(m.FoeHurtIt ? HurtBonus : 0f, "the rival bit it last"),
            QuarryAct.Foe),

        new(StandDownName, static (in QuarryMoment m) =>
            m.KnowsPlayer || m.KnowsFoe
                ? Worth.Cannot("has a quarry")
                : Worth.Of(StandDownWorth, "no quarry sensed"),
            QuarryAct.None),
    ];
}
