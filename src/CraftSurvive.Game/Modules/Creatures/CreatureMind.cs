using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using RustyWorlds.Actors;
using RustyWorlds.Developing;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>Target coordinates and identities used when translating a chosen <see cref="CreatureChoice"/> into a <see cref="Wish"/>.</summary>
internal readonly record struct CreatureWishContext(
    ActorId? QuarryActor,
    Vector3 QuarryFeet,
    Vector3? WaypointFeet,
    Vector3? LastSeenFeet,
    string? ErrandWhy);

/// <summary>
/// Reactive mind for one hunting creature (#13246): owns its saved per-actor <see cref="Dice"/>, its tactical
/// <see cref="Chooser{T}"/> wrapped in <see cref="ChoosingMind{T}"/> (attached to the actor as <see cref="IMind"/>),
/// its reaction-delayed <see cref="CreatureSight"/>, and (for cave-vs-ruin combatants) its quarry <see cref="Chooser{T}"/>.
/// </summary>
internal sealed class CreatureMind : IMindPersistence
{
    private const uint DefaultNonZeroSeed = 1u;
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    private readonly uint initialDiceSeed;
    private readonly Dice dice;
    private readonly CreatureMindProfile profile;
    private readonly Chooser<CreatureMoment> chooser;
    private readonly ChoosingMind<CreatureMoment> choosingMind;
    private readonly Chooser<QuarryMoment>? quarryChooser;
    private readonly CreatureSight sight = new();

    private readonly record struct MindPersistenceMark(
        bool HasSavedState,
        uint DiceState,
        string? ChosenName,
        int SeesCount,
        string? QuarryChosenName);

    private CreatureMoment currentMoment;
    private CreatureWishContext currentWishContext;
    private bool hasPrevFlags;
    private bool prevEngaged, prevInReach, prevCanStrike, prevDisplayActive, prevThreatened, prevBiting, prevSearching, prevHasErrand, prevMeleeWaiting, prevHasPressureTurn, prevStaggered, prevFixtureActive, prevResting;
    private int backOffCount;
    private MindPersistenceMark lastRecordedMark;

    internal CreatureMind(uint diceSeed, CreatureMindProfile profile, bool takesSides)
    {
        this.profile = profile ?? throw new ArgumentNullException(nameof(profile));
        initialDiceSeed = diceSeed == 0u ? DefaultNonZeroSeed : diceSeed;
        dice = new Dice(initialDiceSeed);
        chooser = new Chooser<CreatureMoment>(CreatureChoices.All, profile.Values, dice);
        choosingMind = new ChoosingMind<CreatureMoment>(chooser, _ => currentMoment, BuildWish);
        quarryChooser = takesSides ? new Chooser<QuarryMoment>(QuarryChoices.All, profile.QuarryValues, dice) : null;
        lastRecordedMark = CurrentPersistenceMark();
    }

    /// <summary>Derives a well-separated deterministic 32-bit <see cref="Dice"/> seed from world seed and actor origin.</summary>
    internal static uint DiceSeedFor(ulong worldSeed, ActorOrigin origin)
    {
        ulong hash = FnvOffsetBasis;
        MixU64(ref hash, worldSeed);
        MixU64(ref hash, (ulong)origin.Kind);
        MixText(ref hash, origin.Name);
        if (origin.Place is string place) MixText(ref hash, place);
        MixU64(ref hash, origin.Seed);
        // SplitMix64 finalizer guarantees far-apart first throws even for consecutive herd member numbers (Dice.cs).
        hash ^= hash >> 30;
        hash *= 0xBF58476D1CE4E5B9UL;
        hash ^= hash >> 27;
        hash *= 0x94D049BB133111EBUL;
        hash ^= hash >> 31;
        uint folded = (uint)(hash ^ (hash >> 32));
        return folded == 0u ? DefaultNonZeroSeed : folded;
    }

    internal Dice Dice => dice;

    internal uint InitialDiceSeed => initialDiceSeed;

    internal CreatureMindProfile Profile => profile;

    internal Chooser<CreatureMoment> Chooser => chooser;

    /// <summary><see cref="IMind"/> and <see cref="IExplains"/> part attached directly onto the creature's <see cref="Actor"/>.</summary>
    internal ChoosingMind<CreatureMoment> ChoosingMind => choosingMind;

    internal Chooser<QuarryMoment>? QuarryChooser => quarryChooser;

    internal CreatureSight Sight => sight;

    internal int BackOffCount => backOffCount;

    /// <summary>Currently chosen tactical act (falls back to <see cref="CreatureAct.Idle"/> before first look).</summary>
    internal CreatureAct ChosenAct => chooser.Chosen is CreatureChoice choice ? choice.Act : CreatureAct.Idle;

    /// <summary>Currently chosen quarry target for side-taking cave/ruin creatures.</summary>
    internal QuarryAct ChosenQuarry => quarryChooser?.Chosen is QuarryChoiceOption opt ? opt.Target : QuarryAct.None;

    /// <summary>Whether the actor's dice have rolled or it holds non-default choice state worth saving.</summary>
    internal bool HasNonDefaultState => CurrentPersistenceMark().HasSavedState;

    /// <summary>
    /// Returns whether any persisted mind state (dice roll even if the same tactic won, chosen tactical or quarry act,
    /// pending reaction timers, or clearing a previously saved non-default mind back to default) changed since the
    /// previous check (#13246 R13246-2).
    /// </summary>
    internal bool ConsumePersistenceChange()
    {
        MindPersistenceMark now = CurrentPersistenceMark();
        bool dirty = now != lastRecordedMark && (lastRecordedMark.HasSavedState || now.HasSavedState);
        lastRecordedMark = now;
        return dirty;
    }

    private MindPersistenceMark CurrentPersistenceMark()
    {
        int seesCount = chooser.State.Sees.Count;
        string? chosenName = chooser.Chosen?.Name;
        string? quarryName = quarryChooser?.Chosen?.Name;
        bool hasSaved = dice.State != initialDiceSeed
            || (chooser.Chosen is CreatureChoice c && c.Act is not (CreatureAct.Rest or CreatureAct.Idle))
            || seesCount > 0
            || (quarryChooser?.Chosen is QuarryChoiceOption q && q.Target != QuarryAct.None);
        return new MindPersistenceMark(hasSaved, dice.State, chosenName, seesCount, quarryName);
    }

    /// <summary>Updates reaction-delayed observation of the quarry's body and triggers an immediate look when a change finishes its delay.</summary>
    internal bool ObserveQuarry(in QuarryBody body, bool hasClearLine, float seconds)
    {
        if (!hasClearLine) return false;
        if (!sight.Looks(in body, seconds, profile.Values.Answers)) return false;
        chooser.Happens();
        return true;
    }

    /// <summary>Clears quarry body memory when switching target or returning to rest/idle.</summary>
    internal void ClearSight() => sight.Clear();

    /// <summary>Records that the creature stepped back from a quarry windup so it stops falling for repeated feints.</summary>
    internal void NoteBackedOff() => backOffCount++;

    /// <summary>Resets feint backoff count once the creature commits a bite or calms down.</summary>
    internal void ResetBackOff() => backOffCount = 0;

    /// <summary>
    /// Supplies this update's <see cref="CreatureMoment"/> and fires <see cref="Chooser{T}.Happens"/> or
    /// <see cref="Chooser{T}.Ends"/> whenever a discrete eligibility or phase transition occurred.
    /// </summary>
    internal void Prepare(in CreatureMoment moment, in CreatureWishContext wishContext)
    {
        currentMoment = moment;
        currentWishContext = wishContext;

        bool canStrike = moment.Engaged && !moment.IsTender && !moment.IsRooted && !moment.HasErrand
            && !moment.Staggered && !moment.DisplayActive && !moment.OffFloor
            && moment.ClearLine && moment.CanBeHit && !moment.MeleeWaiting && moment.HasPressureTurn
            && moment.CooledDown && ((moment.InReach && moment.CrawlerCanBite) || moment.CrawlerCanDrop);

        if (!hasPrevFlags)
        {
            hasPrevFlags = true;
            chooser.Happens();
        }
        else
        {
            bool deedEnded = (prevDisplayActive && !moment.DisplayActive)
                || (!prevThreatened && moment.Threatened && !moment.DisplayActive)
                || (prevBiting && !moment.Biting)
                || (prevHasErrand && !moment.HasErrand)
                || (prevStaggered && !moment.Staggered);
            bool stateFlipped = prevEngaged != moment.Engaged
                || prevResting != moment.Resting
                || prevThreatened != moment.Threatened
                || prevInReach != moment.InReach
                || prevCanStrike != canStrike
                || prevSearching != moment.SearchingActive
                || prevHasErrand != moment.HasErrand
                || prevMeleeWaiting != moment.MeleeWaiting
                || prevHasPressureTurn != moment.HasPressureTurn
                || prevFixtureActive != moment.FixtureActive;

            if (deedEnded) chooser.Ends();
            else if (stateFlipped) chooser.Happens();
        }

        prevEngaged = moment.Engaged;
        prevResting = moment.Resting;
        prevInReach = moment.InReach;
        prevCanStrike = canStrike;
        prevDisplayActive = moment.DisplayActive;
        prevThreatened = moment.Threatened;
        prevBiting = moment.Biting;
        prevSearching = moment.SearchingActive;
        prevHasErrand = moment.HasErrand;
        prevMeleeWaiting = moment.MeleeWaiting;
        prevHasPressureTurn = moment.HasPressureTurn;
        prevStaggered = moment.Staggered;
        prevFixtureActive = moment.FixtureActive;
    }

    /// <summary>Advances the quarry <see cref="Chooser{T}"/> by <paramref name="seconds"/> for cave-vs-ruin target selection.</summary>
    internal QuarryAct StepQuarry(float seconds, in QuarryMoment moment, bool forceFresh = false)
    {
        if (quarryChooser is null) return QuarryAct.None;
        if (forceFresh) quarryChooser.Ends();
        quarryChooser.Step(seconds, moment, static m => m);
        return ChosenQuarry;
    }

    /// <summary>Marks quarry commitment as broken (e.g., returned to calm or target died/unreachable).</summary>
    internal void ResetQuarry() => quarryChooser?.Ends();

    /// <summary>Notifies quarry chooser immediately (e.g., creature was struck by player or rival).</summary>
    internal void NotifyQuarryHappened() => quarryChooser?.Happens();

    /// <summary>Delivers RustyWorlds <see cref="News"/> (hurt, landed, missed, broke off, about to go off) to the <see cref="ChoosingMind{T}"/>.</summary>
    internal void NotifyNews(in News news)
    {
        choosingMind.Told(in news);
        if (news.Kind == NewsKind.Hurt) quarryChooser?.Happens();
    }

    /// <summary>
    /// Exports saved <see cref="Dice"/> + <see cref="ChoosingState"/> for <see cref="ActorLedgerCodec"/>.
    /// Returns <see langword="null"/> when untouched so unengaged actors keep the ledger sparse.
    /// </summary>
    public MindSave? CaptureMindSave()
    {
        if (!HasNonDefaultState) return null;
        ChoosingState tactical = chooser.State;
        ChoosingState? quarry = quarryChooser?.State;
        return new MindSave(
            DiceState: dice.State,
            Chosen: tactical.Chosen,
            ForSeconds: Math.Max(0d, tactical.For),
            LooksInSeconds: tactical.LooksIn is double looksIn ? Math.Max(0d, looksIn) : null,
            SeesSeconds: tactical.Sees.Count == 0 ? [] : [.. tactical.Sees.Select(static t => Math.Max(0d, t))],
            QuarryChosen: quarry?.Chosen,
            QuarryForSeconds: quarry is null ? 0d : Math.Max(0d, quarry.For),
            QuarryLooksInSeconds: quarry?.LooksIn is double qLooksIn ? Math.Max(0d, qLooksIn) : null);
    }

    /// <summary>Restores saved per-actor <see cref="Dice"/> and <see cref="ChoosingState"/> after reload.</summary>
    internal void RestoreMindSave(MindSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        dice.State = saved.DiceState;
        chooser.State = new ChoosingState(saved.Chosen, saved.ForSeconds, saved.LooksInSeconds, saved.SeesSeconds);
        if (quarryChooser is not null && (saved.QuarryChosen is not null || saved.QuarryLooksInSeconds is not null))
            quarryChooser.State = new ChoosingState(saved.QuarryChosen, saved.QuarryForSeconds, saved.QuarryLooksInSeconds, []);
        hasPrevFlags = true;
        lastRecordedMark = CurrentPersistenceMark() with { HasSavedState = true };
    }

    /// <summary>Short single-line choice summary suitable for overlay labels and developer rows.</summary>
    internal string ShortSummary()
    {
        if (chooser.Chosen is not CreatureChoice act) return "undecided";
        IReadOnlyList<Choice<CreatureMoment>> list = chooser.List;
        int own = -1, second = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], act)) own = i;
            else if (chooser.WorthOf(i) is { IsPossible: true, Number: > 0 } worth && (second < 0 || worth.Number > chooser.WorthOf(second).Number)) second = i;
        }

        string ownStr = own >= 0 ? chooser.WorthOf(own).ToString() : act.Name;
        string runnerUp = second >= 0 ? string.Create(CultureInfo.InvariantCulture, $" (or {list[second].Name} {chooser.WorthOf(second).Number:0})") : "";
        return string.Create(CultureInfo.InvariantCulture, $"{act.Name} [{ownStr}]{runnerUp}");
    }

    /// <summary>Adds structured quarry, sight, reaction-delay, and dice diagnostics to an <see cref="Inspected"/> report.</summary>
    internal void ExplainDetails(Inspected of, Creature creature, bool seesPlayer, bool alerted)
    {
        ArgumentNullException.ThrowIfNull(of);
        of.Add(About.Does, string.Create(CultureInfo.InvariantCulture,
            $"{(chooser.Chosen?.Name ?? "undecided")} (state={creature.Behavior.State}, clip={creature.Hunter.Member.NamedClip ?? creature.Hunter.Member.Clip.ToString()}, for={chooser.For:0.00}s, nextLook={chooser.Until:0.00}s)"));

        if (creature.Foe is Creature foe)
            of.Add(About.After, $"{foe.Kind.Name}#{foe.Id} ({(creature.FoeClear ? "clear sight" : "called by pack")})");
        else if (alerted)
            of.Add(About.After, "player");

        if (quarryChooser?.Why() is string quarryWhy)
            of.Add(About.Why, $"quarry [{quarryChooser.Chosen?.Name ?? "none"}]: {quarryWhy}");

        of.Add(About.Senses, string.Create(CultureInfo.InvariantCulture,
            $"sees={seesPlayer} alerted={alerted} body=[{sight.Describe()}] answers={profile.Values.Answers:0.00}s dice=0x{dice.State:X8}"));
    }

    private Wish BuildWish(Choice<CreatureMoment> chosen, Knowing knowing)
    {
        CreatureAct act = chosen is CreatureChoice c ? c.Act : CreatureAct.Idle;
        return act switch
        {
            CreatureAct.Strike => new Wish(Way.After, Pace: 1f, Do: "strike", At: currentWishContext.QuarryActor),
            CreatureAct.Display => new Wish(Way.Stay, Pace: 0f, Do: "display", At: currentWishContext.QuarryActor),
            CreatureAct.Pursue => new Wish(Way.After, Pace: 1f, At: currentWishContext.QuarryActor),
            CreatureAct.Flank => currentWishContext.WaypointFeet is Vector3 flankTo
                ? new Wish(Way.To, Toward: flankTo, Pace: 1f, Do: "flank", At: currentWishContext.QuarryActor)
                : new Wish(Way.After, Pace: 1f, Do: "flank", At: currentWishContext.QuarryActor),
            CreatureAct.HoldRing => currentWishContext.WaypointFeet is Vector3 waitTo
                ? new Wish(Way.To, Toward: waitTo, Pace: 0.7f, Do: "hold ring", At: currentWishContext.QuarryActor)
                : new Wish(Way.Stay, Pace: 0f, Do: "hold ring", At: currentWishContext.QuarryActor),
            CreatureAct.StepBack => new Wish(Way.From, Toward: currentWishContext.QuarryFeet, Pace: 1f, Do: "step back", At: currentWishContext.QuarryActor),
            CreatureAct.Search => currentWishContext.LastSeenFeet is Vector3 lastSeen
                ? new Wish(Way.To, Toward: lastSeen, Pace: 0.5f, Do: "search")
                : new Wish(Way.Stay, Pace: 0f, Do: "search"),
            CreatureAct.Tend => currentWishContext.LastSeenFeet is Vector3 errandTo
                ? new Wish(Way.To, Toward: errandTo, Pace: 0.5f, Do: currentWishContext.ErrandWhy ?? "tend")
                : new Wish(Way.Stay, Pace: 0f, Do: currentWishContext.ErrandWhy ?? "tend"),
            CreatureAct.Rest => new Wish(Way.Stay, Pace: 0f, Do: "rest"),
            _ => new Wish(Way.Stay, Pace: 0f),
        };
    }

    private static void MixU64(ref ulong hash, ulong value)
    {
        for (int i = 0; i < 8; i++)
        {
            hash ^= (value >> (i * 8)) & 0xFFUL;
            hash *= FnvPrime;
        }
    }

    private static void MixText(ref ulong hash, string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            hash ^= text[i];
            hash *= FnvPrime;
        }
        hash ^= 0xFFUL;
        hash *= FnvPrime;
    }
}
