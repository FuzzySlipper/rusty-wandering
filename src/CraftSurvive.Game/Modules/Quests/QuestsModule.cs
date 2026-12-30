using System.Globalization;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Questing;
using RustyWorlds.Time;

namespace CraftSurvive.Game.Modules.Quests;

/// <summary>
/// Event-driven frontier asks owner over <see cref="RustyWorlds.Questing.Quests"/> and
/// <see cref="RustyWorlds.Time.Clock"/> (#13247): pairs quests with <see cref="Holdings.Histories"/> for
/// named-item provenance, projects dynamic frontier topics into town conversations, publishes calm prose
/// field notes into the Journal (never a chore checklist), and persists cleanly under <see cref="SaveManifest.Quests"/>.
/// </summary>
internal sealed class QuestsModule : IProductModule, ITimeRules, IFrontierAskHost
{
    internal const string TopicAccept = "ask.silent-signal-post.accept";
    internal const string TopicLater = "ask.silent-signal-post.later";
    internal const string TopicDecline = "ask.silent-signal-post.decline";
    internal const string TopicGiveBack = "ask.silent-signal-post.give-back";
    internal const string TopicDeliver = "ask.silent-signal-post.deliver";
    internal const string TopicReport = "ask.silent-signal-post.report";

    private readonly Holdings holdings;
    private readonly Func<double> readWorldSeconds;
    private readonly ProductUiPublisher? ui;
    private readonly ProductSaveSlot<QuestsSaveSnapshot> saveSlot;
    private readonly QuestKind[] kinds;
    private readonly RustyWorlds.Questing.Quests quests;
    private readonly Dictionary<string, FrontierAskState> asks = new(StringComparer.Ordinal);
    private readonly List<FrontierAskNote> notes = [];
    private readonly List<string> warnings = [];

    private Clock clock;
    private (string TownKey, string TownName, string Service, string Speaker)? activeConversation;
    private bool dirty;
    private bool started;

    internal QuestsModule(
        IEngineContext engine,
        ProductStore saves,
        SaveIdentity identity,
        Holdings holdings,
        Func<double> readWorldSeconds,
        ProductUiPublisher? ui = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(saves);
        this.holdings = holdings ?? throw new ArgumentNullException(nameof(holdings));
        this.readWorldSeconds = readWorldSeconds ?? throw new ArgumentNullException(nameof(readWorldSeconds));
        this.ui = ui;

        saveSlot = new ProductSaveSlot<QuestsSaveSnapshot>(engine, saves, SaveManifest.Quests, new QuestsCodec(identity));
        kinds = [SilentSignalPost.Kind(this)];
        quests = new RustyWorlds.Questing.Quests(kinds, warnings.Add);
        clock = CreateClock(new ClockState(readWorldSeconds()));
        holdings.Provenance.ContainerEnded += OnContainerEnded;
    }

    internal RustyWorlds.Questing.Quests Quests => quests;
    internal Clock Clock => clock;
    internal IReadOnlyList<QuestKind> Kinds => kinds;
    internal IReadOnlyList<string> Warnings => warnings;
    internal bool Unsaved => dirty;

    /// <summary>Resolves the expedition's origin port and nearest upriver settlement (or fallback frontier post) for new asks.</summary>
    internal Func<(string OriginKey, string OriginName, string DestKey, string DestName)>? ResolveFrontierRoute { get; set; }

    /// <summary>Resolves the speaking keeper's display name for a town/service.</summary>
    internal Func<string, string, string?>? ResolveKeeperName { get; set; }

    /// <summary>Optional trading module for paying out the Reckoning House courier stipend on settlement.</summary>
    internal WanderingTradeModule? Trade { get; set; }

    /// <summary>Invoked whenever quest state mutates inventory or wants an expedition autosave.</summary>
    internal Action? OnStateChanged { get; set; }

    /// <summary>Invoked when a quest event adds/removes items from the player's pack so InventoryModule republishes.</summary>
    internal Action? OnInventoryMutated { get; set; }

    /// <summary>Optional witness hook: informs Noticing knowledge when word of a completed ask reaches its asker.</summary>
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
                if (q.IsOpen && q.Has(SilentSignalPost.Accepted) && !q.Has(SilentSignalPost.DispatchDelivered)
                    && asks.TryGetValue(q.Name, out FrontierAskState? ask))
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
        double now = readWorldSeconds();
        clock = CreateClock(new ClockState(now));
        quests.Restore(new QuestsState(0L, []));
        EnsureSeedFrontierAsk();
        dirty = true;
        PublishJournalNotes();
    }

    /// <summary>Advances the quest clock in normal play to match <paramref name="targetSeconds"/>, settling any limits due in order.</summary>
    internal void SyncClockTo(double targetSeconds)
    {
        if (!double.IsFinite(targetSeconds)) return;
        double delta = targetSeconds - clock.Now;
        if (delta > 1e-9d)
        {
            clock.Step(delta);
            holdings.Provenance.StepClock(clock.Now);
        }
        else
        {
            holdings.Provenance.StepClock(Math.Max(clock.Now, targetSeconds));
        }
    }

    /// <summary>Advances the quest clock across sleep, rest, fast travel, or time jumps without inflating play seconds.</summary>
    internal void SyncClockJump(double targetSeconds)
    {
        if (!double.IsFinite(targetSeconds)) return;
        double delta = targetSeconds - clock.Now;
        if (delta > 1e-9d)
        {
            clock.Begin("time-passing", delta);
            clock.Pass();
            holdings.Provenance.StepClock(clock.Now);
        }
        else
        {
            holdings.Provenance.StepClock(Math.Max(clock.Now, targetSeconds));
        }
    }

    /// <summary>Tells <see cref="Quests"/> that an event happened and runs <see cref="Clock.Look"/> immediately.</summary>
    internal void Tell(string what)
    {
        if (!started) return;
        SyncClockTo(readWorldSeconds());
        quests.Tell(what);
        clock.Look();
    }

    /// <summary>Notifies quests that the player opened a town conversation with a keeper.</summary>
    internal void OnTownTalkOpened(TownSite site, string service, string speakerName)
    {
        if (!started) return;
        activeConversation = (site.Key, site.Name, service, speakerName);
        Tell(QuestEvents.TownTalk);
    }

    /// <summary>Clears the active conversation context when the player parts from a keeper.</summary>
    internal void OnTownTalkClosed() => activeConversation = null;

    /// <summary>Notifies quests that items moved, broke, or changed owners (checks <see cref="Histories.Look"/> for awaited dispatches).</summary>
    internal void NotifyItemMoved()
    {
        if (!started) return;
        holdings.Histories.Look();
        Tell(QuestEvents.ItemMoved);
    }

    /// <summary>Notifies quests that the player reached or discovered a named place.</summary>
    internal void NotifyPlaceReached() => Tell(QuestEvents.PlaceReached);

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
    /// Builds dynamic frontier-ask conversation topics for the currently spoken-to town keeper (#13247).
    /// Offers calm, grounded frontier choices (never chore checklists), with clear refusal reasons when a
    /// dispatch is stashed elsewhere or the pack is full.
    /// </summary>
    internal IReadOnlyList<TownExtraTopic> BuildTownTopics(TownSite site, string service)
    {
        if (!started) return [];
        List<TownExtraTopic> topics = [];

        foreach (Quest quest in quests.All)
        {
            if (!quest.IsOpen || !string.Equals(quest.Kind.Name, SilentSignalPost.KindName, StringComparison.Ordinal))
                continue;
            if (!asks.TryGetValue(quest.Name, out FrontierAskState? ask))
                continue;

            bool atOrigin = MatchesTown(site, ask.OriginTownKey, ask.OriginTownName)
                && string.Equals(service, ask.OriginService, StringComparison.OrdinalIgnoreCase);
            bool atDestination = MatchesTown(site, ask.DestinationTownKey, ask.DestinationTownName);

            // 1. Origin keeper: offer Accept / Ask Later / Decline while awaiting player's answer.
            if (atOrigin && quest.Has(SilentSignalPost.WordReachesYou) && !quest.Has(SilentSignalPost.Accepted))
            {
                string deadlineText = FormatWorldTime(ask.DeadlineSeconds);
                string packReason = CanFitDispatchInPack() ? "" : "Your pack is too full to carry the sealed dispatch.";

                topics.Add(new TownExtraTopic(
                    TopicAccept,
                    $"Take the Reckoning House dispatch for {ask.DestinationTownName}",
                    $"Before {deadlineText}",
                    packReason,
                    "service",
                    () => AnswerAsk(quest, ask, FrontierAskAnswer.Yes)));

                if (ask.Answer != FrontierAskAnswer.Later)
                {
                    topics.Add(new TownExtraTopic(
                        TopicLater,
                        "I'll think on the upriver dispatch",
                        "Decide another time",
                        "",
                        TownServices.Talk,
                        () => AnswerAsk(quest, ask, FrontierAskAnswer.Later)));
                }

                topics.Add(new TownExtraTopic(
                    TopicDecline,
                    $"Turn down the dispatch to {ask.DestinationTownName}",
                    "Leave it for another courier",
                    "",
                    "service",
                    () => AnswerAsk(quest, ask, FrontierAskAnswer.No)));
            }

            // 2. Destination settlement: hand over the Reckoning House sealed dispatch.
            if (atDestination && quest.Has(SilentSignalPost.Accepted) && !quest.Has(SilentSignalPost.DispatchDelivered))
            {
                topics.Add(new TownExtraTopic(
                    TopicDeliver,
                    $"Hand over the {ask.DispatchName}",
                    $"For {ask.DestinationTownName}'s signal house",
                    DispatchCarryRefusal(ask),
                    "service",
                    () => DeliverAtDestination(quest, ask, site)));
            }

            // 3. Origin keeper after acceptance: either give it back (before delivery, carrying the dispatch) OR report word home (after delivery).
            if (atOrigin && quest.Has(SilentSignalPost.Accepted))
            {
                if (!quest.Has(SilentSignalPost.DispatchDelivered))
                {
                    topics.Add(new TownExtraTopic(
                        TopicGiveBack,
                        $"Return the {ask.DestinationTownName} dispatch — I can't make the run",
                        "Give the errand back",
                        DispatchCarryRefusal(ask),
                        "service",
                        () => AnswerAsk(quest, ask, FrontierAskAnswer.GivenBack)));
                }
                else if (!ask.AskerInformed)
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

    private void OnContainerEnded(string _, Cause __) => NotifyItemMoved();

    // --- IFrontierAskHost ---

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

    public bool HasAnswer(Quest quest, FrontierAskAnswer answer) =>
        asks.TryGetValue(quest.Name, out FrontierAskState? ask) && ask.Answer == answer;

    public bool IsAskerInformed(Quest quest) =>
        asks.TryGetValue(quest.Name, out FrontierAskState? ask) && ask.AskerInformed && quest.Has(SilentSignalPost.DispatchDelivered);

    public double DeadlineOf(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        double deadline = SilentSignalPost.DefaultDeadlineAfter(clock.Now);
        asks[quest.Name] = ask with { DeadlineSeconds = deadline };
        return deadline;
    }

    public bool IsDeliveryHandedOver(Quest quest) =>
        asks.TryGetValue(quest.Name, out FrontierAskState? ask) && ask.DeliveryHandedOver;

    public bool IsDispatchReturned(Quest quest) =>
        asks.TryGetValue(quest.Name, out FrontierAskState? ask)
        && holdings.Histories.Of(ask.DispatchName) is { IsOver: true, Last.What: "returned" };

    public bool IsDispatchIrrecoverablyGone(Quest quest)
    {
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
        FrontierAskState ask = EnsureAskState(quest);
        if (!CanFitDispatchInPack())
            return "Your pack has no room for the Reckoning House sealed dispatch.";
        asks[quest.Name] = ask with { Answer = FrontierAskAnswer.Yes, AnsweredAtSeconds = clock.Now };
        return null;
    }

    public string? BringDelivery(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        if (holdings.Histories.Of(ask.DispatchName) is { IsOver: true })
            return $"'{ask.DispatchName}' is already gone.";
        if (!holdings.CarriesFollowed(ask.DispatchName, includeSled: true))
        {
            if (holdings.Histories.Of(ask.DispatchName) is null)
            {
                if (!holdings.AddFollowedItem(ItemCatalog.MapCase, ask.DispatchName, new Cause("entrusted", AskerActor(ask))))
                    return "Your pack has no room for the Reckoning House sealed dispatch.";
                holdings.Histories.Await(ask.DispatchName);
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
        asks[quest.Name] = ask with { AskerInformed = true };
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
        string deadline = FormatWorldTime(quest.Until(SilentSignalPost.AlmanacPress) ?? ask.DeadlineSeconds);
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"Carrying the {ask.DispatchName} upriver to {ask.DestinationTownName} before the almanac press closes {deadline}. Bring word back to {ask.AskerName} in {ask.OriginTownName} once the mast log is checked.",
            settled: false);
        MarkDirty();
        OnInventoryMutated?.Invoke();
    }

    public void OnDeclined(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"Left the Reckoning House dispatch for {ask.DestinationTownName} with {ask.AskerName} in {ask.OriginTownName}.",
            settled: true);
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
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.AskerName,
            body: $"Handed back the {ask.DestinationTownName} dispatch at {ask.OriginTownName}; another courier will have to take the upriver run.",
            settled: true);
        MarkDirty();
        if (inventoryMutated)
            OnInventoryMutated?.Invoke();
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
        UpsertNote(
            id: $"ask:{quest.Name}",
            questName: quest.Name,
            heading: $"Silent signal post — {ask.DestinationTownName}",
            speaker: ask.DestinationTownName,
            body: $"Delivered the {ask.DispatchName} to {ask.DestinationTownName}'s signal house. Bring word back to {ask.AskerName} at {ask.OriginTownName} when you next pass through.",
            settled: false);
        MarkDirty();
        if (inventoryMutated)
            OnInventoryMutated?.Invoke();
    }

    public void OnDispatchLost(Quest quest)
    {
        FrontierAskState ask = EnsureAskState(quest);
        holdings.Histories.LetGo(ask.DispatchName);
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
        // What counts is when it was done: if delivered before press time, AlmanacMissed stays false
        // and the traveller can still bring word home later to settle the stipend.
        dirty = true;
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

    private TownExtraTopicOutcome AnswerAsk(Quest quest, FrontierAskState ask, FrontierAskAnswer answer)
    {
        if (!quest.IsOpen)
            return new("That matter is already settled.", "", Done: false);
        if (answer == ask.Answer)
            return new("You have said so already.", "", Done: false);
        if (answer == FrontierAskAnswer.GivenBack && ask.Answer != FrontierAskAnswer.Yes)
            return new("You haven't said that you would take it.", "", Done: false);
        if (answer == FrontierAskAnswer.GivenBack && quest.Has(SilentSignalPost.DispatchDelivered))
            return new("You already delivered that dispatch.", "", Done: false);
        if (answer is FrontierAskAnswer.No or FrontierAskAnswer.Later && ask.Answer == FrontierAskAnswer.Yes)
            return new("You already agreed to take it — you can only give it back.", "", Done: false);
        if (answer == FrontierAskAnswer.Yes && !CanFitDispatchInPack())
            return new("Your pack won't take the tube just now — clear a little room and ask again.", "", Done: false);

        bool inventoryMutated = false;
        if (answer == FrontierAskAnswer.GivenBack)
        {
            string carryRefusal = DispatchCarryRefusal(ask);
            if (carryRefusal.Length > 0)
                return new(carryRefusal, "", Done: false);
            if (!holdings.ConsumeFollowedItem(
                ask.DispatchName,
                new Cause("returned", holdings.Provenance.PlayerActor),
                includeSled: false))
            {
                return new("You haven't got the sealed dispatch in your pack.", "", Done: false);
            }
            inventoryMutated = true;
        }

        asks[quest.Name] = ask with { Answer = answer, AnsweredAtSeconds = clock.Now };
        MarkDirty();
        quests.Tell(QuestEvents.AskAnswered);
        clock.Look();
        if (inventoryMutated)
            OnInventoryMutated?.Invoke();

        return answer switch
        {
            FrontierAskAnswer.Yes => new(
                $"Good. Keep the wax unbroken — {ask.DestinationTownName}'s keeper will know the Reckoning House seal. Bring word back whenever you're next in {ask.OriginTownName}.",
                $"Received {ask.DispatchName} for {ask.DestinationTownName}."),
            FrontierAskAnswer.Later => new(
                "No rush past the press bell, friend. The tube stays behind the bar until you say yea or nay.",
                ""),
            FrontierAskAnswer.No => new(
                $"Fair enough — I'll watch the quay for the next river skiff heading upriver to {ask.DestinationTownName}.",
                $"Declined the {ask.DestinationTownName} dispatch."),
            FrontierAskAnswer.GivenBack => new(
                "No shame in turning back on a hard road. I'll log the tube back for the Reckoners.",
                $"Returned the {ask.DestinationTownName} dispatch."),
            _ => new("", "", Done: false),
        };
    }

    private TownExtraTopicOutcome DeliverAtDestination(Quest quest, FrontierAskState ask, TownSite site)
    {
        if (!holdings.CarriesFollowed(ask.DispatchName, includeSled: false))
            return new("You haven't got the sealed dispatch in your pack.", "", Done: false);

        asks[quest.Name] = ask with { DeliveryHandedOver = true };
        quests.Tell(QuestEvents.TownTalk);
        clock.Look();

        return new(
            $"The Reckoning House seal! Our mast rope parted in the squall two days back — I'll enter the tide marks straight away. Tell {ask.AskerName} at {ask.OriginTownName} the post is back on the glass.",
            $"Delivered {ask.DispatchName} at {ask.DestinationTownName}.");
    }

    private TownExtraTopicOutcome ReportWordHome(Quest quest, FrontierAskState ask)
    {
        asks[quest.Name] = ask with { AskerInformed = true };
        OnAskerInformed?.Invoke(ask.AskerName, quest.Name, clock.Now);
        quests.Tell(QuestEvents.WordBrought);
        clock.Look();

        string stipend = FrontierCurrency.Format(SilentSignalPost.StipendCopper);
        return new(
            $"So the mast rope went in the squall — the Reckoners will be glad to hear the post holds. Here is {stipend} from the house purse for the run.",
            $"Settled {ask.DestinationTownName} signal post report (+{stipend}).");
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
            Answer: FrontierAskAnswer.None,
            AnsweredAtSeconds: null,
            DeliveryHandedOver: false,
            AskerInformed: false);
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

    private static bool MatchesTown(TownSite site, string key, string name) =>
        string.Equals(site.Key, key, StringComparison.OrdinalIgnoreCase)
        || string.Equals(site.Name, name, StringComparison.OrdinalIgnoreCase);
}
