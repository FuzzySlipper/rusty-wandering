using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Noticing;
using RustyWorlds.Questing;
using RustyWorlds.Time;

namespace CraftSurvive.Game.Modules.Quests;

/// <summary>
/// Event-driven frontier asks owner over <see cref="RustyWorlds.Questing.Quests"/>,
/// <see cref="RustyWorlds.Time.Clock"/>, and <see cref="RustyWorlds.Noticing.Knowledge"/> (#13247, #13265):
/// pairs quests with <see cref="Holdings.Histories"/> for named-item provenance, adopts native
/// <see cref="QuestStep.Offers"/> / <see cref="RustyWorlds.Questing.Quests.Answers"/> / <see cref="IQuestRules.Knows"/> /
/// <see cref="Wait.Of"/>, projects dynamic frontier topics into town conversations, publishes calm prose
/// field notes into the Journal (never a chore checklist), and persists cleanly under <see cref="SaveManifest.Quests"/>.
/// </summary>
internal sealed class QuestsModule : IProductModule, ITimeRules, IQuestRules, IFrontierAskHost
{
    internal const string TopicAccept = "ask.silent-signal-post.accept";
    internal const string TopicLater = "ask.silent-signal-post.later";
    internal const string TopicDecline = "ask.silent-signal-post.decline";
    internal const string TopicGiveBack = "ask.silent-signal-post.give-back";
    internal const string TopicDeliver = "ask.silent-signal-post.deliver";
    internal const string TopicReport = "ask.silent-signal-post.report";

    private readonly record struct HistoryMark(int Ever, bool IsOver, string LastWhat, double LastAt);

    private readonly Holdings holdings;
    private readonly Func<double> readWorldSeconds;
    private readonly ProductUiPublisher? ui;
    private readonly ProductSaveSlot<QuestsSaveSnapshot> saveSlot;
    private readonly QuestKind[] kinds;
    private readonly RustyWorlds.Questing.Quests quests;
    private readonly Dictionary<string, FrontierAskState> asks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HistoryMark> observedHistories = new(StringComparer.Ordinal);
    private readonly List<string> changedHistoryScratch = [];
    private readonly List<FrontierAskNote> notes = [];
    private readonly List<string> warnings = [];

    private Knowledge knowledge;
    private bool externalKnowledge;
    private Clock clock;
    private (string TownKey, string TownName, string Service, string Speaker)? activeConversation;
    private bool dirty;
    private bool started;
    private bool inClock;
    private bool pendingInventoryMutation;
    private long itemMovedTellCount;
    private long dispatchWaitEvaluationCount;

    internal QuestsModule(
        IEngineContext engine,
        ProductStore saves,
        SaveIdentity identity,
        Holdings holdings,
        Func<double> readWorldSeconds,
        ProductUiPublisher? ui = null,
        Knowledge? knowledge = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(saves);
        this.holdings = holdings ?? throw new ArgumentNullException(nameof(holdings));
        this.readWorldSeconds = readWorldSeconds ?? throw new ArgumentNullException(nameof(readWorldSeconds));
        this.ui = ui;

        externalKnowledge = knowledge is not null;
        this.knowledge = knowledge ?? new Knowledge(new QuestKnowingRules());

        saveSlot = new ProductSaveSlot<QuestsSaveSnapshot>(engine, saves, SaveManifest.Quests, new QuestsCodec(identity));
        kinds = [SilentSignalPost.Kind(this)];
        quests = new RustyWorlds.Questing.Quests(kinds, warnings.Add, this);
        clock = CreateClock(new ClockState(readWorldSeconds()));
        holdings.Provenance.ContainerEnded += OnContainerEnded;
    }

    internal RustyWorlds.Questing.Quests Quests => quests;
    internal Clock Clock => clock;
    internal Knowledge Knowledge => knowledge;
    internal IReadOnlyList<QuestKind> Kinds => kinds;
    internal IReadOnlyList<string> Warnings => warnings;
    internal bool Unsaved => dirty;
    internal long ItemMovedTellCount => itemMovedTellCount;
    internal long DispatchWaitEvaluationCount => dispatchWaitEvaluationCount;

    /// <summary>Binds the shared world <see cref="Knowledge"/> instance (e.g. from <c>WanderingNoticingModule</c>) before <see cref="Start"/>.</summary>
    internal void BindKnowledge(Knowledge sharedKnowledge, Action? onMutated = null)
    {
        knowledge = sharedKnowledge ?? throw new ArgumentNullException(nameof(sharedKnowledge));
        externalKnowledge = true;
        if (onMutated is not null)
            OnKnowledgeMutated = onMutated;
    }

    /// <summary>Resolves the expedition's origin port and nearest upriver settlement (or fallback frontier post) for new asks.</summary>
    internal Func<(string OriginKey, string OriginName, string DestKey, string DestName)>? ResolveFrontierRoute { get; set; }

    /// <summary>Resolves the speaking keeper's display name for a town/service.</summary>
    internal Func<string, string, string?>? ResolveKeeperName { get; set; }

    /// <summary>Resolves the speaking keeper's <see cref="Knowledge"/> holder id for a town/service (used by <see cref="QuestStep.Offers"/>).</summary>
    internal Func<string, string, string?>? ResolveAskerHolder { get; set; }

    /// <summary>Optional trading module for paying out the Reckoning House courier stipend on settlement.</summary>
    internal WanderingTradeModule? Trade { get; set; }

    /// <summary>Invoked whenever quest state mutates inventory or wants an expedition autosave.</summary>
    internal Action? OnStateChanged { get; set; }

    /// <summary>Invoked when a quest event adds/removes items from the player's pack so InventoryModule republishes.</summary>
    internal Action? OnInventoryMutated { get; set; }

    /// <summary>Invoked whenever a quest writes to shared <see cref="Knowledge"/> so the owning noticing store marks unsaved.</summary>
    internal Action? OnKnowledgeMutated { get; set; }

    /// <summary>Optional witness hook: notified when word of a completed ask reaches its asker.</summary>
    internal Action<string, string, double>? OnAskerInformed { get; set; }

    /// <summary>Statically validates every registered <see cref="QuestKind"/> against <see cref="QuestEvents.All"/>.</summary>
    internal IReadOnlyList<string> CheckKinds() => QuestKind.Check(kinds, QuestEvents.All);

    /// <summary>Formats world seconds as human-readable expedition calendar time (used by <see cref="RustyWorlds.Developing.QuestsDebugModule"/> and <see cref="RustyWorlds.Developing.HistoryDebugModule"/>).</summary>
    internal static string FormatWorldTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0d) return "Day 1, 00:00";
        long day = (long)Math.Floor(seconds / WorldClock.DaySeconds);
        double frac = (seconds / WorldClock.DaySeconds) - day;
        return WorldClock.Describe(new WorldTime(day, Math.Clamp(frac, 0d, 0.999999d)));
    }

    public void Start()
    {
        if (started) return;
        started = true;

        asks.Clear();
        notes.Clear();
        warnings.Clear();

        double now = readWorldSeconds();
        if (saveSlot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: QuestsSaveSnapshot restored })
        {
            foreach (FrontierAskState ask in restored.Asks)
                asks[ask.QuestName] = ask;
            notes.AddRange(restored.Notes);
            quests.Restore(restored.Quests);
            clock = CreateClock(restored.Clock);

            // Re-arm Histories.Await for any still-carried dispatch across reload.
            foreach (Quest q in quests.All)
            {
                if (q.IsOpen && q.Answer == QuestAnswer.Yes && !q.Has(SilentSignalPost.DispatchDelivered)
                    && asks.TryGetValue(q.Name, out FrontierAskState? ask)
                    && holdings.Histories.Of(ask.DispatchName) is { IsOver: false })
                {
                    holdings.Histories.Await(ask.DispatchName);
                }
            }

            SyncClockJump(now);
            dirty = false;
        }
        else
        {
            clock = CreateClock(new ClockState(now));
            quests.Restore(new QuestsState(0L, []));
            EnsureSeedFrontierAsk();
            dirty = false;
        }

        SyncObservedHistories();
        PublishJournalNotes();
    }

    public void Update(ProductStep step)
    {
        if (!started) return;
        SyncClockTo(readWorldSeconds());
    }

    public void Restart()
    {
        asks.Clear();
        notes.Clear();
        warnings.Clear();
        activeConversation = null;
        if (!externalKnowledge)
            knowledge.Restore(new KnowledgeState(0L, []));
        double now = readWorldSeconds();
        clock = CreateClock(new ClockState(now));
        quests.Restore(new QuestsState(0L, []));
        EnsureSeedFrontierAsk();
        SyncObservedHistories();
        dirty = true;
        PublishJournalNotes();
    }

    /// <summary>Advances the quest clock in normal play to match <paramref name="targetSeconds"/>, settling any limits due in order.</summary>
    internal void SyncClockTo(double targetSeconds)
    {
        if (!double.IsFinite(targetSeconds) || inClock) return;
        double delta = targetSeconds - clock.Now;
        if (delta > 1e-9d)
        {
            inClock = true;
            try
            {
                clock.Step(delta);
            }
            finally
            {
                inClock = false;
            }
            holdings.Provenance.StepClock(clock.Now);
            FlushPendingInventoryMutation();
        }
        else
        {
            holdings.Provenance.StepClock(Math.Max(clock.Now, targetSeconds));
        }
    }

    /// <summary>Advances the quest clock across sleep, rest, fast travel, or time jumps without inflating play seconds.</summary>
    internal void SyncClockJump(double targetSeconds)
    {
        if (!double.IsFinite(targetSeconds) || inClock) return;
        double delta = targetSeconds - clock.Now;
        if (delta > 1e-9d)
        {
            inClock = true;
            try
            {
                clock.Begin("time-passing", delta);
                clock.Pass();
            }
            finally
            {
                inClock = false;
            }
            holdings.Provenance.StepClock(clock.Now);
            FlushPendingInventoryMutation();
        }
        else
        {
            holdings.Provenance.StepClock(Math.Max(clock.Now, targetSeconds));
        }
    }

    /// <summary>Tells <see cref="Quests"/> that an event happened (optionally scoped to <paramref name="thing"/> for <see cref="Wait.Of"/>) and runs <see cref="Clock.Look"/> immediately.</summary>
    internal void Tell(string what, string? thing = null)
    {
        if (!started) return;
        if (inClock)
        {
            quests.Tell(what, thing);
            return;
        }
        SyncClockTo(readWorldSeconds());
        quests.Tell(what, thing);
        LookClock();
        FlushPendingInventoryMutation();
    }

    /// <summary>Notifies quests that the player opened a town conversation with a keeper.</summary>
    internal void OnTownTalkOpened(TownSite site, string service, string speakerName)
    {
        if (!started) return;
        activeConversation = (site.Key, site.Name, service, speakerName);
        Tell(QuestEvents.TownTalk, site.Key);
    }

    /// <summary>Clears the active conversation context when the player parts from a keeper.</summary>
    internal void OnTownTalkClosed() => activeConversation = null;

    /// <summary>
    /// Notifies quests that items moved, broke, or changed owners (checks <see cref="Histories.Look"/> for awaited dispatches).
    /// Always scopes <see cref="QuestEvents.ItemMoved"/> tells to affected followed item names so <see cref="Wait.Of"/>
    /// keeps dispatch waits asleep on ordinary unfollowed inventory and trade mutations (#13265 R13265-1).
    /// </summary>
    internal void NotifyItemMoved(string? itemName = null)
    {
        if (!started) return;
        holdings.Histories.Look();
        if (!string.IsNullOrWhiteSpace(itemName))
        {
            RecordObservedHistory(itemName);
            itemMovedTellCount++;
            Tell(QuestEvents.ItemMoved, itemName);
            return;
        }

        changedHistoryScratch.Clear();
        foreach (History history in holdings.Histories.All)
        {
            HistoryMark mark = MarkOf(history);
            if (!observedHistories.TryGetValue(history.Name, out HistoryMark prev) || prev != mark)
            {
                observedHistories[history.Name] = mark;
                changedHistoryScratch.Add(history.Name);
            }
        }

        if (observedHistories.Count > holdings.Histories.All.Count)
        {
            List<string>? stale = null;
            foreach (string tracked in observedHistories.Keys)
            {
                if (holdings.Histories.Of(tracked) is null)
                    (stale ??= []).Add(tracked);
            }
            if (stale is not null)
            {
                foreach (string name in stale)
                    observedHistories.Remove(name);
            }
        }

        if (changedHistoryScratch.Count == 0)
            return;

        string[] affected = changedHistoryScratch.ToArray();
        foreach (string affectedName in affected)
        {
            itemMovedTellCount++;
            Tell(QuestEvents.ItemMoved, affectedName);
        }
    }

    /// <summary>Notifies quests that the player reached or discovered a named place.</summary>
    internal void NotifyPlaceReached(string? thing = null) => Tell(QuestEvents.PlaceReached, thing);

    /// <summary>Returns the persisted ask metadata for <paramref name="questName"/>, if any.</summary>
    internal FrontierAskState? AskOf(string questName) => asks.GetValueOrDefault(questName);

    /// <summary>Current Journal field notes projected as plain UI facts (ordered newest first).</summary>
    internal IReadOnlyList<JournalNoteUiFact> JournalNotesSnapshot() =>
    [
        .. notes
            .OrderByDescending(n => n.RecordedAtSeconds)
            .ThenByDescending(n => n.Id, StringComparer.Ordinal)
            .Select(n => new JournalNoteUiFact(
                n.Id,
                n.Heading,
                n.Speaker,
                FormatWorldTime(n.RecordedAtSeconds),
                n.Body,
                n.Settled)),
    ];

    /// <summary>
    /// Builds dynamic frontier-ask conversation topics for the currently spoken-to town keeper (#13247, #13265).
    /// Offers calm, grounded frontier choices driven by native <see cref="Quest.Asker"/>, <see cref="Quest.Answer"/>,
    /// and <see cref="Quest.IsKnown"/>, with clear refusal reasons when a dispatch is stashed elsewhere or the pack is full.
    /// </summary>
    internal IReadOnlyList<TownExtraTopic> BuildTownTopics(TownSite site, string service) =>
        BuildTownTopics(site.Key, site.Name, service);

    internal IReadOnlyList<TownExtraTopic> BuildTownTopics(string townKey, string townName, string service)
    {
        if (!started) return [];
        List<TownExtraTopic> topics = [];

        foreach (Quest quest in quests.All)
        {
            if (!quest.IsOpen || !string.Equals(quest.Kind.Name, SilentSignalPost.KindName, StringComparison.Ordinal))
                continue;
            if (!asks.TryGetValue(quest.Name, out FrontierAskState? ask))
                continue;

            bool atOrigin = MatchesTown(townKey, townName, ask.OriginTownKey, ask.OriginTownName)
                && string.Equals(service, ask.OriginService, StringComparison.OrdinalIgnoreCase);
            bool atDestination = MatchesTown(townKey, townName, ask.DestinationTownKey, ask.DestinationTownName);

            // 1. Origin keeper: offer Accept (whenever not currently Yes) / Later (only while None) / Decline (while None or Later).
            if (atOrigin && quest.Asker is not null && quest.Answer != QuestAnswer.Yes && !quest.Has(SilentSignalPost.DispatchDelivered))
            {
                string deadlineText = FormatWorldTime(quest.Until(SilentSignalPost.AlmanacPress) ?? ask.DeadlineSeconds);
                string packReason = CanFitDispatchInPack() ? "" : "Your pack is too full to carry the sealed dispatch.";

                topics.Add(new TownExtraTopic(
                    TopicAccept,
                    $"Take the Reckoning House dispatch for {ask.DestinationTownName}",
                    $"Before {deadlineText}",
                    packReason,
                    "service",
                    () => AnswerAsk(quest, ask, QuestAnswer.Yes)));

                if (quest.Answer == QuestAnswer.None)
                {
                    topics.Add(new TownExtraTopic(
                        TopicLater,
                        "I'll think on the upriver dispatch",
                        "Decide another time",
                        "",
                        TownServices.Talk,
                        () => AnswerAsk(quest, ask, QuestAnswer.Later)));
                }

                if (quest.Answer is QuestAnswer.None or QuestAnswer.Later)
                {
                    topics.Add(new TownExtraTopic(
                        TopicDecline,
                        $"Turn down the dispatch to {ask.DestinationTownName}",
                        "Leave it for another courier",
                        "",
                        "service",
                        () => AnswerAsk(quest, ask, QuestAnswer.No)));
                }
            }

            // 2. Destination settlement: hand over the Reckoning House sealed dispatch while carrying it on an accepted ask.
            if (atDestination && quest.Answer == QuestAnswer.Yes && !quest.Has(SilentSignalPost.DispatchDelivered))
            {
                topics.Add(new TownExtraTopic(
                    TopicDeliver,
                    $"Hand over the {ask.DispatchName}",
                    $"For {ask.DestinationTownName}'s signal house",
                    DispatchCarryRefusal(ask),
                    "service",
                    () => DeliverAtDestination(quest, ask)));
            }

            // 3. Origin keeper while Yes (before delivery): give it back; OR after delivery (until asker knows): report word home.
            if (atOrigin && quest.Answer == QuestAnswer.Yes && !quest.Has(SilentSignalPost.DispatchDelivered))
            {
                topics.Add(new TownExtraTopic(
                    TopicGiveBack,
                    $"Return the {ask.DestinationTownName} dispatch — I can't make the run",
                    "Give the errand back",
                    DispatchCarryRefusal(ask),
                    "service",
                    () => AnswerAsk(quest, ask, QuestAnswer.GivenBack)));
            }
            else if (atOrigin && quest.Has(SilentSignalPost.DispatchDelivered) && !quest.IsKnown)
            {
                topics.Add(new TownExtraTopic(
                    TopicReport,
                    $"Report the {ask.DestinationTownName} signal post tally",
                    "Settle with the Reckoning House",
                    "",
                    "service",
                    () => ReportWordHome(quest, ask)));
            }
        }

        return topics;
    }

    internal bool SaveNow()
    {
        if (!started) return true;
        QuestsSaveSnapshot snapshot = new(clock.Read(), quests.Read(), [.. asks.Values], [.. notes]);
        if (!saveSlot.Save(snapshot)) return false;
        dirty = false;
        return true;
    }

    internal bool SaveIfUnsaved() => !dirty || SaveNow();

    public void Dispose() => holdings.Provenance.ContainerEnded -= OnContainerEnded;

    private void OnContainerEnded(string containerId, Cause _)
    {
        if (!started) return;
        holdings.Histories.Look();
        // Scope ItemMoved notifications strictly to followed items whose prior holder was the ended container
        // so Wait.Of wakes only quests watching an affected dispatch.
        foreach (History history in holdings.Histories.All)
        {
            if (history.IsOver && history.Lines.Count >= 2
                && history.Lines[^2].In is Holder prev
                && string.Equals(prev.Thing, containerId, StringComparison.Ordinal))
            {
                RecordObservedHistory(history.Name);
                itemMovedTellCount++;
                Tell(QuestEvents.ItemMoved, history.Name);
            }
        }
    }

    // --- IQuestRules ---

    public bool Knows(string asker, Quest quest)
    {
        if (knowledge.GoesBy(asker, quest.Name, clock.Now).Goes is not Learned learned)
            return false;
        return string.Equals(learned.Account.What, SilentSignalPost.WordDeliveredWhat, StringComparison.Ordinal)
            && learned.Since >= quest.Began;
    }

    // --- IFrontierAskHost ---

    public string OriginTownOf(Quest quest) => EnsureAskState(quest).OriginTownKey;

    public string AskerOf(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        string? resolved = ResolveAskerHolder?.Invoke(ask.OriginTownKey, ask.OriginService);
        return !string.IsNullOrWhiteSpace(resolved)
            ? resolved
            : SilentSignalPost.DefaultAskerHolder(ask.OriginTownKey, ask.OriginService);
    }

    public string DispatchOf(Quest quest) => EnsureAskState(quest).DispatchName;

    public bool IsTalkingToOriginKeeper(Quest quest)
    {
        if (activeConversation is not (string townKey, string townName, string service, string speaker))
            return false;
        FrontierAskState ask = EnsureAskState(quest);
        bool match = (string.Equals(townKey, ask.OriginTownKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(townName, ask.OriginTownName, StringComparison.OrdinalIgnoreCase))
            && string.Equals(service, ask.OriginService, StringComparison.OrdinalIgnoreCase);
        if (match && !string.IsNullOrWhiteSpace(speaker) && !string.Equals(ask.AskerName, speaker, StringComparison.Ordinal))
            asks[quest.Name] = ask with { AskerName = speaker };
        return match;
    }

    public double DeadlineOf(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        double deadline = SilentSignalPost.DefaultDeadlineAfter(clock.Now);
        asks[quest.Name] = ask with { DeadlineSeconds = deadline };
        return deadline;
    }

    public bool IsDeliveryHandedOver(Quest quest)
    {
        dispatchWaitEvaluationCount++;
        return asks.TryGetValue(quest.Name, out FrontierAskState? ask) && ask.DeliveryHandedOver;
    }

    public bool IsDispatchReturned(Quest quest) =>
        asks.TryGetValue(quest.Name, out FrontierAskState? ask)
        && holdings.Histories.Of(ask.DispatchName) is { IsOver: true, Last.What: "returned" };

    public bool IsDispatchIrrecoverablyGone(Quest quest)
    {
        dispatchWaitEvaluationCount++;
        if (!asks.TryGetValue(quest.Name, out FrontierAskState? ask)) return false;
        return holdings.Histories.Of(ask.DispatchName) is { IsOver: true } history
            && !string.Equals(history.Last.What, "returned", StringComparison.Ordinal)
            && !string.Equals(history.Last.What, "delivered", StringComparison.Ordinal);
    }

    public string? BringOriginTalk(Quest quest)
    {
        _ = EnsureAskState(quest);
        return null;
    }

    public string? BringAccepted(Quest quest)
    {
        _ = EnsureAskState(quest);
        if (!CanFitDispatchInPack())
            return "Your pack has no room for the Reckoning House sealed dispatch.";
        if (quest.Answer != QuestAnswer.Yes)
            return quests.Answers(quest, QuestAnswer.Yes, clock.Now);
        return null;
    }

    public string? BringDelivery(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        if (quest.Answer != QuestAnswer.Yes && quests.Answers(quest, QuestAnswer.Yes, clock.Now) is string answerWhy)
            return answerWhy;
        if (holdings.Histories.Of(ask.DispatchName) is { IsOver: true })
            return $"'{ask.DispatchName}' is already gone.";
        if (!holdings.CarriesFollowed(ask.DispatchName, includeSled: true))
        {
            if (holdings.Histories.Of(ask.DispatchName) is null)
            {
                if (!holdings.AddFollowedItem(ItemCatalog.MapCase, ask.DispatchName, new Cause("entrusted", AskerActor(ask))))
                    return "Your pack has no room for the Reckoning House sealed dispatch.";
                holdings.Histories.Await(ask.DispatchName);
                SyncObservedHistories();
            }
            else
            {
                return $"'{ask.DispatchName}' is elsewhere in the world.";
            }
        }
        asks[quest.Name] = ask with { DeliveryHandedOver = true };
        return null;
    }

    public string? BringWordHome(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        InformAskerInKnowledge(quest, ask);
        return null;
    }

    public void OnOffered(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        string deadline = FormatWorldTime(quest.Until(SilentSignalPost.AlmanacPress) ?? ask.DeadlineSeconds);
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"{ask.DestinationTownName}'s quay signal mast has missed two almanac reckonings. {ask.AskerName} at {ask.OriginTownName} is holding a Reckoning House sealed dispatch; the almanac press closes {deadline}.",
            settled: false);
        MarkDirty();
    }

    public void OnAccepted(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        // When re-accepting after returning an earlier tube (Later -> Yes -> GivenBack -> Yes), preserve the returned
        // tube's history untouched and issue a fresh followed provenance name for the new handover.
        if (holdings.Histories.Of(ask.DispatchName) is { IsOver: true })
        {
            string nextName = SilentSignalPost.NextDispatchName(ask.QuestName, name => holdings.Histories.Of(name) is not null);
            ask = ask with { DispatchName = nextName };
            asks[quest.Name] = ask;
        }

        ActorId askerActor = AskerActor(ask);
        if (holdings.Histories.Of(ask.DispatchName) is null)
        {
            bool added = holdings.AddFollowedItem(
                ItemCatalog.MapCase,
                ask.DispatchName,
                new Cause("entrusted", askerActor));
            if (!added)
                throw new InvalidOperationException("No room in pack for the Reckoning House sealed dispatch.");
        }

        holdings.Histories.Await(ask.DispatchName);
        SyncObservedHistories();
        string deadline = FormatWorldTime(quest.Until(SilentSignalPost.AlmanacPress) ?? ask.DeadlineSeconds);
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"Carrying the {ask.DispatchName} upriver to {ask.DestinationTownName} before the almanac press closes {deadline}. Bring word back to {ask.AskerName} in {ask.OriginTownName} once the mast log is checked.",
            settled: false);
        MarkDirty();
        pendingInventoryMutation = true;
    }

    public void OnDeclined(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        string deadline = FormatWorldTime(quest.Until(SilentSignalPost.AlmanacPress) ?? ask.DeadlineSeconds);
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"Left the Reckoning House dispatch for {ask.DestinationTownName} with {ask.AskerName} in {ask.OriginTownName}; the almanac press closes {deadline}.",
            settled: false);
        MarkDirty();
    }

    public void OnGivenBack(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        bool inventoryMutated = false;
        if (holdings.Histories.Of(ask.DispatchName) is not { IsOver: true, Last.What: "returned" })
        {
            if (!holdings.ConsumeFollowedItem(ask.DispatchName, new Cause("returned", holdings.Provenance.PlayerActor), includeSled: false))
                throw new InvalidOperationException($"Cannot settle given-back without returning '{ask.DispatchName}'.");
            inventoryMutated = true;
        }
        holdings.Histories.LetGo(ask.DispatchName);
        SyncObservedHistories();
        string deadline = FormatWorldTime(quest.Until(SilentSignalPost.AlmanacPress) ?? ask.DeadlineSeconds);
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"Handed back the {ask.DestinationTownName} dispatch at {ask.OriginTownName}; another courier will have to take the upriver run before {deadline}.",
            settled: false);
        MarkDirty();
        if (inventoryMutated)
            pendingInventoryMutation = true;
    }

    public void OnDispatchDelivered(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        bool inventoryMutated = false;
        if (holdings.CarriesFollowed(ask.DispatchName, includeSled: true))
        {
            holdings.ConsumeFollowedItem(ask.DispatchName, new Cause("delivered", holdings.Provenance.PlayerActor), includeSled: true);
            inventoryMutated = true;
        }
        holdings.Histories.LetGo(ask.DispatchName);
        SyncObservedHistories();

        // The traveller knows firsthand that the dispatch was delivered; the Port Lee asker does not know yet until told.
        RecordPlayerDeliveryKnowledge(quest);

        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.DestinationTownName,
            body: $"Delivered the {ask.DispatchName} to {ask.DestinationTownName}'s signal house. Bring word back to {ask.AskerName} at {ask.OriginTownName} when you next pass through.",
            settled: false);
        MarkDirty();
        if (inventoryMutated)
            pendingInventoryMutation = true;
    }

    public void OnDispatchLost(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        holdings.Histories.LetGo(ask.DispatchName);
        SyncObservedHistories();
        string how = holdings.Histories.Of(ask.DispatchName)?.Last.What ?? "lost";
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"The {ask.DispatchName} was {how} before reaching {ask.DestinationTownName}.",
            settled: true);
        MarkDirty();
    }

    public void OnWordBroughtHome(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        Trade?.GrantStipend(SilentSignalPost.StipendCopper);
        string stipend = FrontierCurrency.Format(SilentSignalPost.StipendCopper);
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"Brought word of {ask.DestinationTownName}'s signal tally back to {ask.AskerName} in {ask.OriginTownName}. The Reckoning House settled {stipend} for the run.",
            settled: true);
        MarkDirty();
    }

    public void OnAlmanacPress(Quest quest)
    {
        // What counts is when it was done: if delivered before press time, AlmanacDeclined/AlmanacGivenBack/AlmanacMissed
        // stay false and the traveller can still bring word home later to settle the stipend.
        dirty = true;
    }

    public void OnAlmanacDeclined(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"Left the Reckoning House dispatch for {ask.DestinationTownName} with {ask.AskerName} in {ask.OriginTownName}; the almanac has gone to press.",
            settled: true);
        MarkDirty();
    }

    public void OnAlmanacGivenBack(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        holdings.Histories.LetGo(ask.DispatchName);
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"Handed back the {ask.DestinationTownName} dispatch at {ask.OriginTownName}; the Reckoning House almanac has gone to press.",
            settled: true);
        MarkDirty();
    }

    public void OnAlmanacMissed(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        holdings.Histories.LetGo(ask.DispatchName);
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"The Reckoning House almanac went to press without {ask.DestinationTownName}'s signal tally.",
            settled: true);
        MarkDirty();
    }

    // --- Topic execution ---

    private TownExtraTopicOutcome AnswerAsk(Quest quest, FrontierAskState ask, QuestAnswer answer)
    {
        SyncClockTo(readWorldSeconds());
        if (!quest.IsOpen)
            return new("That matter is already settled.", "", Done: false);
        if (answer == QuestAnswer.GivenBack && quest.Has(SilentSignalPost.DispatchDelivered))
            return new("You already delivered that dispatch.", "", Done: false);
        if (answer == QuestAnswer.Yes && !CanFitDispatchInPack())
            return new("Your pack won't take the tube just now — clear a little room and ask again.", "", Done: false);

        if (answer == QuestAnswer.GivenBack)
        {
            string carryRefusal = DispatchCarryRefusal(ask);
            if (carryRefusal.Length > 0)
                return new(carryRefusal, "", Done: false);
        }

        string? refused = quests.Answers(quest, answer, clock.Now);
        if (refused is not null)
            return new(refused, "", Done: false);

        if (answer == QuestAnswer.GivenBack)
        {
            if (!holdings.ConsumeFollowedItem(
                ask.DispatchName,
                new Cause("returned", holdings.Provenance.PlayerActor),
                includeSled: false))
            {
                return new("You haven't got the sealed dispatch in your pack.", "", Done: false);
            }
            pendingInventoryMutation = true;
        }

        MarkDirty();
        LookClock();
        FlushPendingInventoryMutation();

        FrontierAskState current = asks.GetValueOrDefault(quest.Name) ?? ask;
        return answer switch
        {
            QuestAnswer.Yes => new(
                $"Good. Keep the wax unbroken — {current.DestinationTownName}'s keeper will know the Reckoning House seal. Bring word back whenever you're next in {current.OriginTownName}.",
                $"Received {current.DispatchName} for {current.DestinationTownName}."),
            QuestAnswer.Later => new(
                "No rush past the press bell, friend. The tube stays behind the bar until you say yea or nay.",
                ""),
            QuestAnswer.No => new(
                $"Fair enough — I'll watch the quay for the next river skiff heading upriver to {current.DestinationTownName}.",
                $"Declined the {current.DestinationTownName} dispatch."),
            QuestAnswer.GivenBack => new(
                "No shame in turning back on a hard road. I'll log the tube back for the Reckoners.",
                $"Returned the {current.DestinationTownName} dispatch."),
            _ => new("", "", Done: false),
        };
    }

    private TownExtraTopicOutcome DeliverAtDestination(Quest quest, FrontierAskState ask)
    {
        SyncClockTo(readWorldSeconds());
        if (!holdings.CarriesFollowed(ask.DispatchName, includeSled: false))
            return new("You haven't got the sealed dispatch in your pack.", "", Done: false);

        asks[quest.Name] = ask with { DeliveryHandedOver = true };
        itemMovedTellCount++;
        quests.Tell(QuestEvents.ItemMoved, ask.DispatchName);
        LookClock();
        SyncObservedHistories();
        FlushPendingInventoryMutation();

        return new(
            $"The Reckoning House seal! Our mast rope parted in the squall two days back — I'll enter the tide marks straight away. Tell {ask.AskerName} at {ask.OriginTownName} the post is back on the glass.",
            $"Delivered {ask.DispatchName} at {ask.DestinationTownName}.");
    }

    private TownExtraTopicOutcome ReportWordHome(Quest quest, FrontierAskState ask)
    {
        SyncClockTo(readWorldSeconds());
        string asker = InformAskerInKnowledge(quest, ask);
        OnAskerInformed?.Invoke(asker, quest.Name, clock.Now);
        quests.Tell(QuestEvents.WordBrought, quest.Name);
        LookClock();
        FlushPendingInventoryMutation();

        string stipend = FrontierCurrency.Format(SilentSignalPost.StipendCopper);
        return new(
            $"So the mast rope went in the squall — the Reckoners will be glad to hear the post holds. Here is {stipend} from the house purse for the run.",
            $"Settled {ask.DestinationTownName} signal post report (+{stipend}).");
    }

    private void LookClock()
    {
        if (inClock) return;
        inClock = true;
        try
        {
            clock.Look();
        }
        finally
        {
            inClock = false;
        }
    }

    private void FlushPendingInventoryMutation()
    {
        if (!pendingInventoryMutation) return;
        pendingInventoryMutation = false;
        OnInventoryMutated?.Invoke();
    }

    private Account RecordPlayerDeliveryKnowledge(Quest quest)
    {
        Account learned = knowledge.Learns(
            SilentSignalPost.PlayerHolderId,
            new Account(quest.Name, SilentSignalPost.WordDeliveredWhat)
            {
                At = clock.Now,
                By = SilentSignalPost.PlayerHolderId,
                Sure = Sure.Certain,
            },
            How.Found,
            clock.Now).Account;
        OnKnowledgeMutated?.Invoke();
        return learned;
    }

    private string InformAskerInKnowledge(Quest quest, FrontierAskState ask)
    {
        string asker = quest.Asker ?? AskerOf(quest);
        Account playerAccount = knowledge.GoesBy(SilentSignalPost.PlayerHolderId, quest.Name, clock.Now).Goes?.Account
            ?? RecordPlayerDeliveryKnowledge(quest);
        _ = knowledge.Hears(asker, SilentSignalPost.PlayerHolderId, playerAccount, How.Told, clock.Now);
        OnKnowledgeMutated?.Invoke();
        return asker;
    }

    // --- Helpers ---

    private Clock CreateClock(ClockState savedState) =>
        new(
            this,
            [
                new Due("what quests wait for", () => quests.NextAt, quests.SettleAt),
                new LooksAgain("quests", quests.Look),
            ],
            savedState);

    private void EnsureSeedFrontierAsk()
    {
        if (quests.All.Any(q => string.Equals(q.Kind.Name, SilentSignalPost.KindName, StringComparison.Ordinal)))
            return;
        Quest seed = quests.Take(SilentSignalPost.KindName, clock.Now);
        _ = EnsureAskState(seed);
    }

    private FrontierAskState EnsureAskState(Quest quest)
    {
        if (asks.TryGetValue(quest.Name, out FrontierAskState? existing))
            return existing;

        (string originKey, string originName, string destKey, string destName) = ResolveFrontierRoute?.Invoke()
            ?? (SilentSignalPost.DefaultOriginTownKey, SilentSignalPost.DefaultOriginTownName,
                SilentSignalPost.DefaultDestinationTownKey, SilentSignalPost.DefaultDestinationTownName);

        string service = SilentSignalPost.DefaultOriginService;
        string askerName = ResolveKeeperName?.Invoke(originKey, service) is { Length: > 0 } resolved
            ? resolved
            : $"{originName} Innkeeper";

        FrontierAskState created = new(
            QuestName: quest.Name,
            OriginTownKey: originKey,
            OriginTownName: originName,
            OriginService: service,
            AskerName: askerName,
            DestinationTownKey: destKey,
            DestinationTownName: destName,
            DispatchName: SilentSignalPost.DispatchNameFor(quest.Name),
            DeadlineSeconds: SilentSignalPost.DefaultDeadlineAfter(clock.Now),
            DeliveryHandedOver: false);
        asks[quest.Name] = created;
        return created;
    }

    private ActorId AskerActor(FrontierAskState ask) =>
        holdings.Provenance.RegisterActor(ask.OriginTownKey, $"keeper:{ask.OriginService}", ask.AskerName);

    private bool CanFitDispatchInPack()
    {
        if (holdings.PackLoad + ItemCatalog.MapCase.CarryCost > ItemCatalog.CarryLimit)
            return false;
        return holdings.Held().Count < InventorySlots.Count;
    }

    private string DispatchCarryRefusal(FrontierAskState ask)
    {
        if (holdings.CarriesFollowed(ask.DispatchName, includeSled: false))
            return "";
        return holdings.CarriesFollowed(ask.DispatchName, includeSled: true)
            ? "The sealed dispatch is stowed on your sled. Bring it in your pack."
            : "You are not carrying the Reckoning House sealed dispatch.";
    }

    private void UpsertNote(string id, string questName, string heading, string speaker, string body, bool settled)
    {
        FrontierAskNote entry = new(id, questName, heading, speaker, clock.Now, body, settled);
        int idx = notes.FindIndex(n => string.Equals(n.Id, id, StringComparison.Ordinal));
        if (idx >= 0) notes[idx] = entry;
        else notes.Add(entry);
        PublishJournalNotes();
    }

    private void PublishJournalNotes() => ui?.PublishJournalNotes(JournalNotesSnapshot());

    private void MarkDirty()
    {
        dirty = true;
        OnStateChanged?.Invoke();
    }

    private static HistoryMark MarkOf(History history) =>
        history.Lines.Count > 0
            ? new(history.Ever, history.IsOver, history.Last.What, history.Last.At)
            : new(history.Ever, history.IsOver, "", 0d);

    private void RecordObservedHistory(string name)
    {
        if (holdings.Histories.Of(name) is History history)
            observedHistories[name] = MarkOf(history);
        else
            observedHistories.Remove(name);
    }

    private void SyncObservedHistories()
    {
        observedHistories.Clear();
        foreach (History history in holdings.Histories.All)
            observedHistories[history.Name] = MarkOf(history);
    }

    private static bool MatchesTown(string siteKey, string siteName, string key, string name) =>
        string.Equals(siteKey, key, StringComparison.OrdinalIgnoreCase)
        || string.Equals(siteName, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Fallback <see cref="IKnowingRules"/> used when <see cref="QuestsModule"/> runs standalone without <c>WanderingNoticingModule</c>.</summary>
    private sealed class QuestKnowingRules : IKnowingRules
    {
        public double Lasts(string holder, Learned learned) => double.PositiveInfinity;

        public string Time(double at) => FormatWorldTime(at);

        public string Say(Account account) =>
            string.Equals(account.What, SilentSignalPost.WordDeliveredWhat, StringComparison.Ordinal)
                ? $"word reached home that {account.Matter} is done"
                : $"{account.Matter}: {account.What}";
    }
}
