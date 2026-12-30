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
/// Reactive mind for one hunting creature (#13246, #13266): owns its saved per-actor <see cref="Dice"/>, its tactical
/// <see cref="Chooser{T}"/> wrapped in <see cref="ChoosingMind{T}"/> (attached to the actor as <see cref="IMind"/>),
/// its reaction-delayed <see cref="CreatureSight"/>, its optional living <see cref="Courage"/> heart, and
/// (for cave-vs-ruin combatants) its quarry <see cref="Chooser{T}"/>.
/// </summary>
internal sealed class CreatureMind : IMindPersistence
{
    private const uint DefaultNonZeroSeed = 1u;
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;
    private const double NowEpsilonSeconds = 1e-6d;

    private readonly uint initialDiceSeed;
    private readonly Dice dice;
    private readonly CreatureMindProfile profile;
    private readonly Chooser<CreatureMoment> chooser;
    private readonly ChoosingMind<CreatureMoment> choosingMind;
    private readonly Chooser<QuarryMoment>? quarryChooser;
    private readonly Courage? courage;
    private readonly CreatureSight sight = new();
    private readonly HashSet<ulong> knownLost = [];
    private readonly List<SavedPendingPackLoss> pendingLost = [];

    private readonly record struct MindPersistenceMark(
        bool HasSavedState,
        uint DiceState,
        string? ChosenName,
        int SeesCount,
        string? QuarryChosenName,
        Heart Heart,
        int Broke,
        bool FightsOn,
        int SeenFell,
        int SeenRan,
        int SeenLeader,
        int ComingCount,
        int KnownLostCount,
        int PendingLostCount,
        int FearCount,
        int ForQuarterSeconds,
        int SafeHalfSeconds);

    private CreatureFeelings? feelings;
    private Func<string>? getHolderName;
    private Func<double>? getClockSeconds;
    private SavedFearCause[]? pendingRestoredFears;
    private double heartLookInSeconds;
    private double fleeBlockedSeconds;
    private Vector2? lastFleeCheckPos;
    private float lastFleeCheckThreatDist;
    private Vector2? fleeFrom;
    private bool recordedFinalFlightFear;
    private CreatureMoment currentMoment;
    private CreatureWishContext currentWishContext;
    private bool hasPrevFlags;
    private bool prevEngaged, prevInReach, prevCanStrike, prevDisplayActive, prevThreatened, prevBiting, prevSearching, prevHasErrand, prevMeleeWaiting, prevHasPressureTurn, prevStaggered, prevFixtureActive, prevResting, prevSafeToRest;
    private Heart prevHeart;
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
        courage = profile.Courage is CreatureCourageProfile cp ? new Courage(cp.Values) : null;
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

    /// <summary>Optional <see cref="RustyWorlds.Actors.Courage"/> heart; <see langword="null"/> for steadfast constructs, fixtures, tenders, and fog horrors (#13266).</summary>
    internal Courage? Courage => courage;

    /// <summary>Whether this creature has a living <see cref="RustyWorlds.Actors.Courage"/> heart that can waver and break (#13266).</summary>
    internal bool HasCourage => courage is not null;

    /// <summary>Current heart standing; steadfast kinds always report <see cref="Heart.Steady"/>.</summary>
    internal Heart Heart => courage?.Is ?? Heart.Steady;

    /// <summary>Whether this creature was cornered and called <see cref="Courage.Stands"/>.</summary>
    internal bool FightsOn => courage?.FightsOn ?? false;

    /// <summary>Optional world-planar origin this creature is fleeing away from (quarry or herd defender, #13266).</summary>
    internal Vector2? FleeFrom
    {
        get => fleeFrom;
        set => fleeFrom = value;
    }

    internal bool RecordedFinalFlightFear
    {
        get => recordedFinalFlightFear;
        set => recordedFinalFlightFear = value;
    }

    internal CreatureSight Sight => sight;

    internal int BackOffCount => backOffCount;

    /// <summary>Binds live <see cref="CreatureFeelings"/> lookup for persistence and fear evaluation (#13266).</summary>
    internal void BindFeelings(CreatureFeelings liveFeelings, Func<string> holderName, Func<double> clockSeconds)
    {
        feelings = liveFeelings ?? throw new ArgumentNullException(nameof(liveFeelings));
        getHolderName = holderName ?? throw new ArgumentNullException(nameof(holderName));
        getClockSeconds = clockSeconds ?? throw new ArgumentNullException(nameof(clockSeconds));
        if (pendingRestoredFears is { Length: > 0 } restored)
        {
            feelings.RestoreCauses(getHolderName(), restored, getClockSeconds());
            pendingRestoredFears = null;
        }
    }

    /// <summary>Whether this creature already knows packmate <paramref name="mate"/> is lost.</summary>
    internal bool KnowsLost(ActorId mate) => knownLost.Contains(mate.Value);

    /// <summary>Whether this creature already knows or is currently reacting to packmate <paramref name="mate"/>'s loss.</summary>
    internal bool KnowsOrSeesLost(ActorId mate)
    {
        if (knownLost.Contains(mate.Value)) return true;
        for (int i = 0; i < pendingLost.Count; i++)
            if (pendingLost[i].ActorId == mate.Value) return true;
        return false;
    }

    /// <summary>Records a sight-gated packmate fall/flight on <see cref="Courage"/> with individual reaction delay (#13266).</summary>
    internal bool SeePackLoss(ActorId mate, Loss loss, bool wasLeader, float delaySeconds)
    {
        if (courage is null || KnowsOrSeesLost(mate)) return false;
        float clampedDelay = MathF.Max(0f, delaySeconds);
        courage.Sees(loss, clampedDelay);
        if (wasLeader) courage.Sees(Loss.Leader, clampedDelay);
        if (clampedDelay <= NowEpsilonSeconds)
        {
            if (knownLost.Count < CourageSave.MaxKnownLostCount) knownLost.Add(mate.Value);
            heartLookInSeconds = 0d;
        }
        else if (pendingLost.Count < CourageSave.MaxPendingLostCount)
        {
            pendingLost.Add(new SavedPendingPackLoss(mate.Value, clampedDelay));
        }

        return true;
    }

    /// <summary>Clears a packmate that fled and rallied back into sight so it counts as a friend again (#13266).</summary>
    internal void ClearLostKnown(ActorId mate)
    {
        knownLost.Remove(mate.Value);
        for (int i = pendingLost.Count - 1; i >= 0; i--)
        {
            if (pendingLost[i].ActorId == mate.Value) pendingLost.RemoveAt(i);
        }
    }

    /// <summary>Forces an immediate <see cref="Courage.Look"/> on the next mind step (e.g. when wounded or shaken).</summary>
    internal void ForceHeartLook() => heartLookInSeconds = 0d;

    /// <summary>
    /// Advances <see cref="Courage"/> and pending pack-loss timers by <paramref name="seconds"/>.
    /// Returns <see langword="true"/> when a heart look is due now.
    /// </summary>
    internal bool StepCourage(float seconds, bool isSafe)
    {
        if (courage is null) return false;
        float dt = MathF.Max(0f, seconds);
        heartLookInSeconds = Math.Max(0d, heartLookInSeconds - dt);
        for (int i = pendingLost.Count - 1; i >= 0; i--)
        {
            double left = pendingLost[i].InSeconds - dt;
            if (left > NowEpsilonSeconds)
            {
                pendingLost[i] = pendingLost[i] with { InSeconds = left };
                continue;
            }

            if (knownLost.Count < CourageSave.MaxKnownLostCount) knownLost.Add(pendingLost[i].ActorId);
            pendingLost.RemoveAt(i);
        }

        bool news = courage.Step(dt, isSafe);
        return news || heartLookInSeconds <= NowEpsilonSeconds;
    }

    /// <summary>Evaluates <see cref="Courage.Look"/> with <paramref name="sum"/> and schedules the next periodic look.</summary>
    internal bool LookHeart(in Worth sum)
    {
        if (courage is null || profile.Courage is null) return false;
        heartLookInSeconds = profile.Courage.LookEverySeconds;
        bool changed = courage.Look(in sum);
        if (changed) chooser.Happens();
        return changed;
    }

    /// <summary>Cornered broken beast has nowhere to flee: calls <see cref="Courage.Stands"/> and fights on without wavering again (#13266).</summary>
    internal bool StandCornered()
    {
        if (courage is null || courage.FightsOn) return false;
        courage.Stands();
        fleeFrom = null;
        ResetFleeProgress();
        chooser.Ends();
        return true;
    }

    /// <summary>Tracks blocked flee progress so a broken beast pinned against an obstacle stands and fights instead of freezing (#13266).</summary>
    internal double TrackFleeProgress(Vector2 pos, float threatDistance, float seconds, float progressMetres)
    {
        if (lastFleeCheckPos is Vector2 prev)
        {
            float moved = Vector2.Distance(pos, prev);
            float opened = threatDistance - lastFleeCheckThreatDist;
            if (moved < progressMetres && opened < progressMetres)
                fleeBlockedSeconds += Math.Max(0f, seconds);
            else
                fleeBlockedSeconds = Math.Max(0d, fleeBlockedSeconds - (seconds * 0.5d));
        }

        lastFleeCheckPos = pos;
        lastFleeCheckThreatDist = threatDistance;
        return fleeBlockedSeconds;
    }

    internal void ResetFleeProgress()
    {
        fleeBlockedSeconds = 0d;
        lastFleeCheckPos = null;
        lastFleeCheckThreatDist = 0f;
    }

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
        Heart heart = courage?.Is ?? Heart.Steady;
        int broke = courage?.Broke ?? 0;
        bool fightsOn = courage?.FightsOn ?? false;
        int seenFell = courage?.Of(Loss.Fell) ?? 0;
        int seenRan = courage?.Of(Loss.Ran) ?? 0;
        int seenLeader = courage?.Of(Loss.Leader) ?? 0;
        int comingCount = courage is not null ? courage.State.Coming.Count : 0;
        int fearCount = CaptureActiveFears().Length;
        bool hasCourageState = HasNonDefaultCourageState(fearCount);
        int forQuarter = courage is not null && heart != Heart.Steady ? (int)Math.Floor(courage.For * 4d) : 0;
        int safeHalf = courage is not null && heart == Heart.Broken ? (int)Math.Floor(courage.Safe * 2d) : 0;

        bool hasSaved = dice.State != initialDiceSeed
            || (chooser.Chosen is CreatureChoice c && c.Act is not (CreatureAct.Rest or CreatureAct.Idle))
            || seesCount > 0
            || (quarryChooser?.Chosen is QuarryChoiceOption q && q.Target != QuarryAct.None)
            || hasCourageState;
        return new MindPersistenceMark(
            hasSaved, dice.State, chosenName, seesCount, quarryName,
            heart, broke, fightsOn, seenFell, seenRan, seenLeader, comingCount,
            knownLost.Count, pendingLost.Count, fearCount, forQuarter, safeHalf);
    }

    private bool HasNonDefaultCourageState(int activeFearCount) =>
        courage is not null
        && (courage.Is != Heart.Steady
            || courage.Broke > 0
            || courage.FightsOn
            || courage.Of(Loss.Fell) > 0
            || courage.Of(Loss.Ran) > 0
            || courage.Of(Loss.Leader) > 0
            || courage.State.Coming.Count > 0
            || knownLost.Count > 0
            || pendingLost.Count > 0
            || activeFearCount > 0
            || fleeFrom.HasValue);

    private SavedFearCause[] CaptureActiveFears() =>
        feelings is not null && getHolderName is not null && getClockSeconds is not null
            ? feelings.CaptureCauses(getHolderName(), getClockSeconds())
            : pendingRestoredFears ?? [];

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

        bool canStrike = moment.Engaged && moment.Heart != Heart.Broken && !moment.IsTender && !moment.IsRooted && !moment.HasErrand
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
                || prevFixtureActive != moment.FixtureActive
                || prevHeart != moment.Heart
                || prevSafeToRest != moment.SafeToRest;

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
        prevHeart = moment.Heart;
        prevSafeToRest = moment.SafeToRest;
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
        if (news.Kind == NewsKind.Hurt)
        {
            quarryChooser?.Happens();
            ForceHeartLook();
        }
        else if (news.Kind is NewsKind.BrokeOff or NewsKind.AboutToGoOff)
        {
            ForceHeartLook();
        }
    }

    /// <summary>
    /// Exports saved <see cref="Dice"/> + <see cref="ChoosingState"/> + optional <see cref="CourageSave"/> for <see cref="ActorLedgerCodec"/>.
    /// Returns <see langword="null"/> when untouched so unengaged actors keep the ledger sparse.
    /// </summary>
    public MindSave? CaptureMindSave()
    {
        if (!HasNonDefaultState) return null;
        ChoosingState tactical = chooser.State;
        ChoosingState? quarry = quarryChooser?.State;
        CourageSave? courageSave = CaptureCourageSave();
        return new MindSave(
            DiceState: dice.State,
            Chosen: tactical.Chosen,
            ForSeconds: Math.Max(0d, tactical.For),
            LooksInSeconds: tactical.LooksIn is double looksIn ? Math.Max(0d, looksIn) : null,
            SeesSeconds: tactical.Sees.Count == 0 ? [] : [.. tactical.Sees.Select(static t => Math.Max(0d, t))],
            QuarryChosen: quarry?.Chosen,
            QuarryForSeconds: quarry is null ? 0d : Math.Max(0d, quarry.For),
            QuarryLooksInSeconds: quarry?.LooksIn is double qLooksIn ? Math.Max(0d, qLooksIn) : null,
            Courage: courageSave);
    }

    private CourageSave? CaptureCourageSave()
    {
        if (courage is null) return null;
        SavedFearCause[] activeFears = CaptureActiveFears();
        if (!HasNonDefaultCourageState(activeFears.Length)) return null;
        CourageState st = courage.State;
        int[] seen = new int[CourageSave.LossKindCount];
        for (int i = 0; i < Math.Min(seen.Length, st.Seen.Count); i++) seen[i] = Math.Max(0, st.Seen[i]);
        SavedLossToCome[] coming = st.Coming.Count == 0
            ? []
            : [.. st.Coming.Take(CourageSave.MaxComingCount).Select(static item => new SavedLossToCome((byte)item.Loss, Math.Max(0d, item.In)))];
        ulong[]? knownArr = knownLost.Count == 0 ? null : [.. knownLost.Order().Take(CourageSave.MaxKnownLostCount)];
        SavedPendingPackLoss[]? pendingArr = pendingLost.Count == 0
            ? null
            : [.. pendingLost.Take(CourageSave.MaxPendingLostCount).Select(static p => new SavedPendingPackLoss(p.ActorId, Math.Max(0d, p.InSeconds)))];
        return new CourageSave(
            Heart: (byte)st.Is,
            ForSeconds: Math.Max(0d, st.For),
            Sum: st.Sum,
            Broke: Math.Max(0, st.Broke),
            FightsOn: st.FightsOn,
            SafeSeconds: Math.Max(0d, st.Safe),
            Seen: seen,
            Coming: coming,
            LookInSeconds: Math.Max(0d, heartLookInSeconds),
            KnownLostActors: knownArr,
            PendingLostActors: pendingArr,
            FearCauses: activeFears.Length == 0 ? null : activeFears,
            FleeFromX: fleeFrom?.X,
            FleeFromZ: fleeFrom?.Y);
    }

    /// <summary>Restores saved per-actor <see cref="Dice"/>, <see cref="ChoosingState"/>, and <see cref="CourageState"/> after reload.</summary>
    internal void RestoreMindSave(MindSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        dice.State = saved.DiceState;
        chooser.State = new ChoosingState(saved.Chosen, saved.ForSeconds, saved.LooksInSeconds, saved.SeesSeconds);
        if (quarryChooser is not null && (saved.QuarryChosen is not null || saved.QuarryLooksInSeconds is not null))
            quarryChooser.State = new ChoosingState(saved.QuarryChosen, saved.QuarryForSeconds, saved.QuarryLooksInSeconds, []);
        if (courage is not null && saved.Courage is CourageSave cs)
        {
            LossToCome[] coming = cs.Coming.Length == 0
                ? []
                : [.. cs.Coming.Select(static c => new LossToCome((Loss)c.Loss, c.InSeconds))];
            courage.State = new CourageState(
                (Heart)cs.Heart,
                cs.ForSeconds,
                cs.Sum,
                cs.Broke,
                cs.FightsOn,
                cs.SafeSeconds,
                cs.Seen,
                coming);
            heartLookInSeconds = cs.LookInSeconds;
            knownLost.Clear();
            if (cs.KnownLostActors is not null)
                foreach (ulong id in cs.KnownLostActors) knownLost.Add(id);
            pendingLost.Clear();
            if (cs.PendingLostActors is not null)
                pendingLost.AddRange(cs.PendingLostActors);
            fleeFrom = cs.FleeFromX is float fx && cs.FleeFromZ is float fz ? new Vector2(fx, fz) : null;
            recordedFinalFlightFear = courage.Broke > courage.Values.Returns;
            if (cs.FearCauses is { Length: > 0 } fears)
            {
                if (feelings is not null && getHolderName is not null && getClockSeconds is not null)
                    feelings.RestoreCauses(getHolderName(), fears, getClockSeconds());
                else
                    pendingRestoredFears = fears;
            }
        }
        hasPrevFlags = true;
        prevHeart = Heart;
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
        string heartTag = courage is null ? ""
            : courage.FightsOn ? " · cornered"
            : courage.Is != Heart.Steady ? $" · {courage.Is.ToString().ToLowerInvariant()}"
            : "";
        return string.Create(CultureInfo.InvariantCulture, $"{act.Name} [{ownStr}]{runnerUp}{heartTag}");
    }

    /// <summary>Adds structured quarry, courage, sight, reaction-delay, and dice diagnostics to an <see cref="Inspected"/> report.</summary>
    internal void ExplainDetails(Inspected of, Creature creature, bool seesPlayer, bool alerted)
    {
        ArgumentNullException.ThrowIfNull(of);
        of.Add(About.Does, string.Create(CultureInfo.InvariantCulture,
            $"{(chooser.Chosen?.Name ?? "undecided")} (state={creature.Behavior.State}, clip={creature.Hunter.Member.NamedClip ?? creature.Hunter.Member.Clip.ToString()}, for={chooser.For:0.00}s, nextLook={chooser.Until:0.00}s)"));

        if (creature.Foe is Creature foe)
            of.Add(About.After, $"{foe.Kind.Name}#{foe.Id} ({(creature.FoeClear ? "clear sight" : "called by pack")})");
        else if (alerted)
            of.Add(About.After, "player");

        if (courage is not null)
        {
            if (courage.Why() is not null)
                courage.Explain(of);
            else
                of.Add(About.Why, "their heart: steady (not yet tested)");
            of.Add(About.Why, string.Create(CultureInfo.InvariantCulture,
                $"heart status: {courage.Is} for={courage.For:0.00}s broke={courage.Broke}/{courage.Values.Returns} fightsOn={courage.FightsOn} safe={courage.Safe:0.0}s losses=fell:{courage.Of(Loss.Fell)},ran:{courage.Of(Loss.Ran)},leader:{courage.Of(Loss.Leader)}"));
        }
        else
        {
            of.Add(About.Why, "their heart: steadfast (never wavers)");
        }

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
            CreatureAct.Flee => new Wish(Way.From, Toward: currentWishContext.QuarryFeet, Pace: 1f, Do: "flee", At: currentWishContext.QuarryActor),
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
