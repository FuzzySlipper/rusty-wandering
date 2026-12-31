using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Wildlife;
using RustyWorlds.Actors;
using RustyWorlds.Developing;
using RustyWorlds.Minding;
using RustyWorlds.Noticing;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// Per-kind courage heart parameters derived from <see cref="WildlifeKind"/> traits (#13266, <c>docs/minds.md</c>).
/// Steadfast kinds (Prime ruin constructs, fixtures, tenders, and fog horrors) return <see langword="null"/> from
/// <see cref="For"/> so they never waver or break.
/// </summary>
internal sealed record CreatureCourageProfile(
    CourageValues Values,
    float Starts,
    float WoundsPenalty,
    float LossFellPenalty,
    float LossRanPenalty,
    float LossLeaderPenalty,
    float OutnumberedPenalty,
    float MaxOutnumberedPenalty,
    float FriendBonus,
    float MaxFriendBonus,
    float MaxFearPenalty,
    float HerdDefensePenalty,
    double LookEverySeconds)
{
    private const float StandardWavers = 40f;
    private const float StandardBreaks = 20f;
    private const float StandardClearly = 5f;
    private const float StandardWaversFor = 0.8f;
    private const float HeavyWaversFor = 0.9f;
    private const float ApexWaversFor = 1.0f;
    private const float StandardRests = 6f;
    private const float HeavyRests = 7f;
    private const float ApexRests = 8f;
    private const int StandardReturns = 1;
    private const double DefaultLookEverySeconds = 0.33d;
    private const float MaxOutnumberedPack = 16f;
    private const float MaxOutnumberedSolitary = 12f;

    /// <summary>
    /// Builds a living hunting kind's <see cref="CreatureCourageProfile"/> from its authored <see cref="WildlifeKind"/> traits,
    /// or returns <see langword="null"/> for steadfast kinds (Prime ruin constructs, fixtures, tenders, and fog horrors).
    /// </summary>
    internal static CreatureCourageProfile? For(WildlifeKind kind, bool isRuinConstruct)
    {
        ArgumentNullException.ThrowIfNull(kind);
        WildlifeHunt hunt = kind.Hunt ?? throw new InvalidDataException($"{kind.Id} has no hunt rules");

        // Prime ruin constructs, rooted fixtures, ruin tenders, and fog horrors never lose heart (#13266, docs/minds.md).
        if (isRuinConstruct || hunt.Fixture is not null || hunt.Tends || hunt.Fog is not null)
            return null;

        // Pack predators: braver together, shaken by packmate falls/flights.
        if (hunt.Pack is not null)
        {
            bool smallPack = kind.Body.SizeClass == WildlifeSizeClass.Small;
            CourageValues packValues = new()
            {
                Wavers = StandardWavers,
                Breaks = StandardBreaks,
                Clearly = StandardClearly,
                WaversFor = StandardWaversFor,
                Rests = StandardRests,
                Returns = StandardReturns,
            };
            return smallPack
                ? new CreatureCourageProfile(
                    Values: packValues,
                    Starts: 48f,
                    WoundsPenalty: 36f,
                    LossFellPenalty: 14f,
                    LossRanPenalty: 9f,
                    LossLeaderPenalty: 12f,
                    OutnumberedPenalty: 8f,
                    MaxOutnumberedPenalty: MaxOutnumberedPack,
                    FriendBonus: 6f,
                    MaxFriendBonus: 24f,
                    MaxFearPenalty: 22f,
                    HerdDefensePenalty: 60f,
                    LookEverySeconds: DefaultLookEverySeconds)
                : new CreatureCourageProfile(
                    Values: packValues,
                    Starts: 52f,
                    WoundsPenalty: 38f,
                    LossFellPenalty: 14f,
                    LossRanPenalty: 9f,
                    LossLeaderPenalty: 14f,
                    OutnumberedPenalty: 8f,
                    MaxOutnumberedPenalty: MaxOutnumberedPack,
                    FriendBonus: 6f,
                    MaxFriendBonus: 20f,
                    MaxFearPenalty: 22f,
                    HerdDefensePenalty: 60f,
                    LookEverySeconds: DefaultLookEverySeconds);
        }

        // Apex beasts (huge / towering overworld predators): stubborn, waver only when badly hurt or rattled.
        if (kind.Body.SizeClass is WildlifeSizeClass.Huge or WildlifeSizeClass.Towering)
        {
            bool towering = kind.Body.SizeClass == WildlifeSizeClass.Towering;
            return new CreatureCourageProfile(
                Values: new CourageValues
                {
                    Wavers = StandardWavers,
                    Breaks = StandardBreaks,
                    Clearly = StandardClearly,
                    WaversFor = ApexWaversFor,
                    Rests = ApexRests,
                    Returns = StandardReturns,
                },
                Starts: towering ? 68f : 64f,
                WoundsPenalty: towering ? 48f : 46f,
                LossFellPenalty: 10f,
                LossRanPenalty: 6f,
                LossLeaderPenalty: 6f,
                OutnumberedPenalty: 6f,
                MaxOutnumberedPenalty: MaxOutnumberedSolitary,
                FriendBonus: 5f,
                MaxFriendBonus: 15f,
                MaxFearPenalty: 20f,
                HerdDefensePenalty: towering ? 72f : 68f,
                LookEverySeconds: DefaultLookEverySeconds);
        }

        // Small-band / pair cave predators (glass-courser, hummock).
        if (kind.GroupMaximum > 1)
        {
            bool broad = kind.Body.SizeClass is WildlifeSizeClass.Broad or WildlifeSizeClass.Large;
            return new CreatureCourageProfile(
                Values: new CourageValues
                {
                    Wavers = StandardWavers,
                    Breaks = StandardBreaks,
                    Clearly = StandardClearly,
                    WaversFor = broad ? HeavyWaversFor : StandardWaversFor,
                    Rests = broad ? HeavyRests : StandardRests,
                    Returns = StandardReturns,
                },
                Starts: broad ? 60f : 56f,
                WoundsPenalty: broad ? 42f : 40f,
                LossFellPenalty: broad ? 14f : 16f,
                LossRanPenalty: broad ? 8f : 10f,
                LossLeaderPenalty: broad ? 8f : 10f,
                OutnumberedPenalty: 6f,
                MaxOutnumberedPenalty: MaxOutnumberedSolitary,
                FriendBonus: broad ? 6f : 8f,
                MaxFriendBonus: broad ? 12f : 16f,
                MaxFearPenalty: broad ? 18f : 20f,
                HerdDefensePenalty: 60f,
                LookEverySeconds: DefaultLookEverySeconds);
        }

        // Solitary heavy/broad cave predators (mouldback, drowner, drop-sloth, salt-monitor).
        if (kind.Body.SizeClass is WildlifeSizeClass.Broad or WildlifeSizeClass.Large)
        {
            return new CreatureCourageProfile(
                Values: new CourageValues
                {
                    Wavers = StandardWavers,
                    Breaks = StandardBreaks,
                    Clearly = StandardClearly,
                    WaversFor = HeavyWaversFor,
                    Rests = HeavyRests,
                    Returns = StandardReturns,
                },
                Starts: 60f,
                WoundsPenalty: 39f,
                LossFellPenalty: 10f,
                LossRanPenalty: 6f,
                LossLeaderPenalty: 6f,
                OutnumberedPenalty: 6f,
                MaxOutnumberedPenalty: MaxOutnumberedSolitary,
                FriendBonus: 5f,
                MaxFriendBonus: 15f,
                MaxFearPenalty: 18f,
                HerdDefensePenalty: 64f,
                LookEverySeconds: DefaultLookEverySeconds);
        }

        // Solitary agile/medium cave predators (root-adder, ribbon-stalker, stalk-bill, plume-neck).
        return new CreatureCourageProfile(
            Values: new CourageValues
            {
                Wavers = StandardWavers,
                Breaks = StandardBreaks,
                Clearly = StandardClearly,
                WaversFor = StandardWaversFor,
                Rests = StandardRests,
                Returns = StandardReturns,
            },
            Starts: 60f,
            WoundsPenalty: 40f,
            LossFellPenalty: 12f,
            LossRanPenalty: 8f,
            LossLeaderPenalty: 8f,
            OutnumberedPenalty: 6f,
            MaxOutnumberedPenalty: MaxOutnumberedSolitary,
            FriendBonus: 5f,
            MaxFriendBonus: 15f,
            MaxFearPenalty: 20f,
            HerdDefensePenalty: 64f,
            LookEverySeconds: DefaultLookEverySeconds);
    }
}

/// <summary>
/// Recent packmate loss (death or flight) retained for sight-gated <see cref="Courage.Sees"/> noticing
/// and wall-safe ally counting (<c>docs/minds-in-code.md</c>, #13266).
/// </summary>
internal sealed record PackLossEvent(
    ActorId Who,
    string PackKey,
    ICreatureGround Space,
    Vector3 WorldFeet,
    Vector3 WorldChest,
    Loss Kind,
    bool WasLeader,
    double AtSeconds);

/// <summary>
/// Shared <see cref="Feelings"/> fear store for living wildlife and cave predators (modeled on
/// <c>Crossroads.Ring.Hearsay</c>, #13266). Tracks fading fear reasons (herd defense strikes,
/// blasts/gunfire, prior flights) that feed into <see cref="Courage.Look"/> and <see cref="IExplains"/>.
/// </summary>
internal sealed class CreatureFeelings : IFeelingRules, IKnowingRules, IExplains
{
    /// <summary>Quarry target key for general fright (e.g. blasts or gunfire) affecting all threats.</summary>
    internal const string AnyThreat = "any";

    /// <summary>Quarry target key for fear specifically directed at the player.</summary>
    internal const string PlayerThreat = "player";

    /// <summary>Target key for direct herd-defender counter-strike shock, capped separately from normal combat noise fear (#13266 R13266-1).</summary>
    internal const string HerdDefenseThreat = "herd";

    private const double DefaultMemorySeconds = 600d;

    private readonly Feelings feelings;
    private int serial;

    internal CreatureFeelings(Knowledge? sharedKnowledge = null)
    {
        Knowledge knowledge = sharedKnowledge ?? new Knowledge(this);
        feelings = new Feelings(this, knowledge, static (_, _, _, _) => { });
    }

    /// <summary>Total active fading fear held by <paramref name="who"/> toward <paramref name="toward"/> plus general fright and herd-defense shock at <paramref name="now"/>.</summary>
    internal float FearToward(string who, string toward, double now)
    {
        if (string.IsNullOrEmpty(who)) return 0f;
        double sum = GeneralFearToward(who, toward, now) + HerdDefenseFear(who, now);
        return (float)Math.Max(0d, sum);
    }

    /// <summary>Active general combat fear (blasts, gunfire, prior escapes) held by <paramref name="who"/> toward <paramref name="toward"/>, excluding direct herd-defense shock.</summary>
    internal float GeneralFearToward(string who, string toward, double now)
    {
        if (string.IsNullOrEmpty(who)) return 0f;
        double sum = feelings.Of(who, AnyThreat, now).Fear;
        if (!string.IsNullOrEmpty(toward)
            && !string.Equals(toward, AnyThreat, StringComparison.Ordinal)
            && !string.Equals(toward, HerdDefenseThreat, StringComparison.Ordinal))
            sum += feelings.Of(who, toward, now).Fear;
        return (float)Math.Max(0d, sum);
    }

    /// <summary>Active fading shock held by <paramref name="who"/> from a direct overworld herd-defender counter-strike.</summary>
    internal float HerdDefenseFear(string who, double now) =>
        string.IsNullOrEmpty(who) ? 0f : (float)Math.Max(0d, feelings.Of(who, HerdDefenseThreat, now).Fear);

    /// <summary>Records a fading fear cause on <paramref name="who"/> toward <paramref name="toward"/>.</summary>
    internal void RecordFear(string who, string toward, string what, float fear, double fadesSeconds, double now)
    {
        if (string.IsNullOrEmpty(who) || string.IsNullOrEmpty(toward) || string.IsNullOrWhiteSpace(what)) return;
        if (!(fear > 0f && float.IsFinite(fear)) || !(fadesSeconds > 0d && double.IsFinite(fadesSeconds))) return;
        string matter = string.Create(CultureInfo.InvariantCulture, $"fear:{++serial}");
        feelings.Feels(who, matter, new Felt(toward, what, Liking: 0d, Fear: fear, Fades: fadesSeconds), now);
    }

    /// <summary>Captures currently active (un-faded) fear causes held by <paramref name="who"/> for <see cref="CourageSave"/>.</summary>
    internal SavedFearCause[] CaptureCauses(string who, double now)
    {
        if (string.IsNullOrEmpty(who)) return [];
        IReadOnlyList<Relation> relations = feelings.Read(now);
        List<SavedFearCause> active = [];
        foreach (Relation rel in relations)
        {
            if (!string.Equals(rel.Who, who, StringComparison.Ordinal)) continue;
            foreach (Cause cause in rel.Causes)
            {
                if (cause.Settled is not null || cause.Fear <= 0d) continue;
                double fades = cause.Fades ?? DefaultMemorySeconds;
                if (cause.At(now).Fear <= 1e-4d) continue;
                active.Add(new SavedFearCause(rel.Toward, cause.What, Math.Max(0d, cause.Since), cause.Fear, fades));
                if (active.Count >= CourageSave.MaxFearCauseCount) return [.. active];
            }
        }

        return active.Count == 0 ? [] : [.. active];
    }

    /// <summary>Restores persisted fear causes for <paramref name="who"/> onto the live <see cref="Feelings"/> store.</summary>
    internal void RestoreCauses(string who, IReadOnlyList<SavedFearCause> causes, double now)
    {
        if (string.IsNullOrEmpty(who) || causes.Count == 0) return;
        feelings.Forget(who, now);
        foreach (SavedFearCause saved in causes)
        {
            if (saved.Fear <= 0d || saved.FadesSeconds <= 0d) continue;
            // Preserve exact original Since when clock >= Since; if a test harness reset its clock, preserve remaining strength at now.
            double since = saved.SinceSeconds <= now ? saved.SinceSeconds : now;
            if (now >= since + saved.FadesSeconds) continue;
            string matter = string.Create(CultureInfo.InvariantCulture, $"fear:{++serial}");
            feelings.Feels(who, matter, new Felt(saved.Toward, saved.What, Liking: 0d, Fear: saved.Fear, Fades: saved.FadesSeconds), since);
        }
    }

    /// <summary>Forgets all feelings held by <paramref name="who"/> when the creature dies or leaves.</summary>
    internal void Forget(string who, double now)
    {
        if (!string.IsNullOrEmpty(who)) feelings.Forget(who, now);
    }

    /// <summary>Clears all tracked creature feelings (e.g. on module restart).</summary>
    internal void Clear(double now) => feelings.Restore([], now);

    /// <summary>Forwards live <see cref="Feelings"/> diagnostics into RustyWorlds <see cref="Inspector"/>.</summary>
    public void Explain(Inspected of) => feelings.Explain(of);

    Felt? IFeelingRules.Feels(string who, Learned learned, Feelings of, double at) => null;
    Limits IFeelingRules.Limits(string who, string toward) => new(double.NegativeInfinity, double.PositiveInfinity);
    double IKnowingRules.Lasts(string holder, Learned learned) => DefaultMemorySeconds;
}
