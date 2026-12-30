using System.Globalization;
using CraftSurvive.Game.Modules.Sky;
using RustyWorlds.Questing;

namespace CraftSurvive.Game.Modules.Quests;

/// <summary>
/// Event names told to <see cref="RustyWorlds.Questing.Quests.Tell"/> across Wandering (#13247, #13265).
/// Passed to <see cref="QuestKind.Check"/> in tests so every <see cref="Wait.On"/> entry is statically verified.
/// </summary>
internal static class QuestEvents
{
    internal const string TownTalk = "town.talk";
    internal const string AskAnswered = "quest.answered";
    internal const string PlaceReached = "place.reached";
    internal const string ItemMoved = "item.moved";
    internal const string WordBrought = "word.brought";

    internal static readonly IReadOnlyList<string> All =
    [
        TownTalk,
        AskAnswered,
        PlaceReached,
        ItemMoved,
        WordBrought,
    ];
}

/// <summary>
/// Persisted per-quest frontier ask context pairing a <see cref="Quest"/> with its places, speaker display name,
/// and followed dispatch (#13247, #13265). Asker identity, answer state, answer timestamps, and whether the asker
/// knows it is done live natively in <see cref="QuestState"/> and <see cref="RustyWorlds.Noticing.Knowledge"/>.
/// </summary>
internal sealed record FrontierAskState(
    string QuestName,
    string OriginTownKey,
    string OriginTownName,
    string OriginService,
    string AskerName,
    string DestinationTownKey,
    string DestinationTownName,
    string DispatchName,
    double DeadlineSeconds,
    bool DeliveryHandedOver);

/// <summary>One plain-prose expedition field note recorded when word reaches the traveller or an ask turns (#13247).</summary>
internal sealed record FrontierAskNote(
    string Id,
    string QuestName,
    string Heading,
    string Speaker,
    double RecordedAtSeconds,
    string Body,
    bool Settled);

/// <summary>Callbacks supplied by <see cref="QuestsModule"/> so <see cref="SilentSignalPost"/> stays pure, testable, and event-driven.</summary>
internal interface IFrontierAskHost
{
    string OriginTownOf(Quest quest);
    string AskerOf(Quest quest);
    string DispatchOf(Quest quest);
    bool IsTalkingToOriginKeeper(Quest quest);
    double DeadlineOf(Quest quest);
    bool IsDeliveryHandedOver(Quest quest);
    bool IsDispatchReturned(Quest quest);
    bool IsDispatchIrrecoverablyGone(Quest quest);
    string? BringOriginTalk(Quest quest);
    string? BringAccepted(Quest quest);
    string? BringDelivery(Quest quest);
    string? BringWordHome(Quest quest);
    void OnOffered(Quest quest);
    void OnAccepted(Quest quest);
    void OnDeclined(Quest quest);
    void OnGivenBack(Quest quest);
    void OnDispatchDelivered(Quest quest);
    void OnDispatchLost(Quest quest);
    void OnWordBroughtHome(Quest quest);
    void OnAlmanacPress(Quest quest);
    void OnAlmanacDeclined(Quest quest);
    void OnAlmanacGivenBack(Quest quest);
    void OnAlmanacMissed(Quest quest);
}

/// <summary>
/// Wandering's first event-driven frontier ask (<c>wiki/wandering-years/towns-and-explorers.md</c>, #13247, #13265):
/// an upriver settlement's quay signal mast has missed two almanac reckonings, and the host at Port Lee holds a
/// Reckoning House sealed dispatch (<see cref="Inventory.ItemCatalog.MapCase"/>, tracked in <see cref="RustyWorlds.Containers.Histories"/>)
/// bound for that settlement before the Reckoning House almanac goes to press.
/// <para>
/// Follows Rusty Worlds' settled rules (<c>docs/quests.md</c>, <c>docs/quests-in-code.md</c>):
/// <list type="bullet">
/// <item>Native offered-quest contract: <see cref="QuestStep.Offers"/> names the asker in <see cref="RustyWorlds.Noticing.Knowledge"/> terms,
/// <see cref="RustyWorlds.Questing.Quests.Answers"/> owns <see cref="QuestAnswer"/> transitions (an answer ends nothing: after
/// <see cref="QuestAnswer.Later"/>, <see cref="QuestAnswer.No"/>, or <see cref="QuestAnswer.GivenBack"/> the traveller can still say
/// <see cref="QuestAnswer.Yes"/> while the ask stays open), and <see cref="IQuestRules.Knows"/> derives <see cref="Quest.IsKnown"/> from
/// <see cref="RustyWorlds.Noticing.Knowledge.GoesBy"/>.</item>
/// <item>Event-driven waits scoped via <see cref="Wait.Of"/> and <see cref="RustyWorlds.Questing.Quests.Tell(string, string?)"/>;
/// no town maintenance checklists or radiant kill/collect chores.</item>
/// <item><em>What counts is when it was done</em>: the <see cref="Limit"/> (<c>almanac-press</c>) opens deadline waits guarded by
/// <c>!q.Has(DispatchDelivered)</c>, so delivering the dispatch on time lets the traveller report back and settle after the press date.</item>
/// <item>Two distinct moments for delivery (<c>dispatch-delivered</c>) and settling word back home (<c>word-brought-home</c> via <see cref="Quest.IsKnown"/>).</item>
/// <item>Selling, stashing, or dropping the sealed dispatch keeps the ask open as long as the dispatch still exists; only irrecoverable loss/destruction ends it as <c>dispatch-lost</c>.</item>
/// </list>
/// </para>
/// </summary>
internal static class SilentSignalPost
{
    internal const string KindName = "silent-signal-post";

    internal const string DefaultOriginService = "inn";
    internal const string DefaultOriginTownKey = "town:Port Lee";
    internal const string DefaultOriginTownName = "Port Lee";
    internal const string DefaultDestinationTownKey = "town:Brackwater";
    internal const string DefaultDestinationTownName = "Brackwater";
    internal const string BaseDispatchName = "Reckoning House sealed dispatch";

    /// <summary>Account <c>What</c> token stored in <see cref="RustyWorlds.Noticing.Knowledge"/> when word reaches the asker that a quest is done.</summary>
    internal const string WordDeliveredWhat = "quest-done";

    /// <summary>Canonical player holder name in <see cref="RustyWorlds.Noticing.Knowledge"/>.</summary>
    internal const string PlayerHolderId = "player";

    /// <summary>Reckoning House almanac press window after the traveller first hears word (3 expedition days).</summary>
    internal const double AlmanacPressDays = 3d;

    /// <summary>Modest Reckoning House courier stipend paid in frontier coin when word is brought back (2 silver).</summary>
    internal const ulong StipendCopper = 20UL;

    // Wait names (persisted in SaveManifest.Quests)
    internal const string WordReachesYou = "word-reaches-you";
    internal const string Accepted = "accepted";
    internal const string Declined = "declined";
    internal const string GivenBack = "given-back";
    internal const string DispatchDelivered = "dispatch-delivered";
    internal const string DispatchLost = "dispatch-lost";
    internal const string WordBroughtHome = "word-brought-home";
    internal const string AlmanacDeclined = "almanac-declined";
    internal const string AlmanacGivenBack = "almanac-given-back";
    internal const string AlmanacMissed = "almanac-missed";

    // Limit name
    internal const string AlmanacPress = "almanac-press";

    // End names
    internal const string EndSettled = "settled";
    internal const string EndDeclined = "declined";
    internal const string EndGivenBack = "given-back";
    internal const string EndDispatchLost = "dispatch-lost";
    internal const string EndAlmanacPrinted = "almanac-printed";

    internal static readonly IReadOnlyList<string> AllEnds =
    [
        EndSettled,
        EndDeclined,
        EndGivenBack,
        EndDispatchLost,
        EndAlmanacPrinted,
    ];

    /// <summary>Fallback <see cref="RustyWorlds.Noticing.Knowledge"/> holder id for a town keeper when no live person id is bound.</summary>
    internal static string DefaultAskerHolder(string originTownKey, string originService) =>
        $"keeper:{originTownKey}:{originService}";

    /// <summary>Builds the initial provenance name for a quest's Reckoning House sealed dispatch.</summary>
    internal static string DispatchNameFor(string questName)
    {
        if (string.IsNullOrWhiteSpace(questName)) return BaseDispatchName;
        int comma = questName.LastIndexOf(',');
        if (comma >= 0 && int.TryParse(questName[(comma + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) && num > 1)
            return string.Create(CultureInfo.InvariantCulture, $"{BaseDispatchName} #{num}");
        return BaseDispatchName;
    }

    /// <summary>Allocates the next unused dispatch provenance name when a traveller re-accepts an ask after giving back an earlier tube.</summary>
    internal static string NextDispatchName(string questName, Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        string baseName = DispatchNameFor(questName);
        if (!exists(baseName)) return baseName;
        string firstReissue = $"{baseName} (reissued)";
        if (!exists(firstReissue)) return firstReissue;
        for (int n = 2; ; n++)
        {
            string candidate = string.Create(CultureInfo.InvariantCulture, $"{baseName} (reissued {n})");
            if (!exists(candidate)) return candidate;
        }
    }

    /// <summary>Computes the almanac press deadline in world seconds: noon <see cref="AlmanacPressDays"/> days after hearing word.</summary>
    internal static double DefaultDeadlineAfter(double heardAtSeconds)
    {
        double heardDay = Math.Floor(heardAtSeconds / WorldClock.DaySeconds);
        return (heardDay + AlmanacPressDays + 0.5d) * WorldClock.DaySeconds;
    }

    /// <summary>Constructs the statically verifiable <see cref="QuestKind"/> wired to <paramref name="host"/>.</summary>
    internal static QuestKind Kind(IFrontierAskHost host)
    {
        ArgumentNullException.ThrowIfNull(host);

        return new QuestKind(
            KindName,
            AllEnds,
            [
                new Wait(WordReachesYou, host.IsTalkingToOriginKeeper, host.OnOffered)
                {
                    AtFirst = true,
                    On = [QuestEvents.TownTalk],
                    Of = host.OriginTownOf,
                    Offers = host.AskerOf,
                    Opens = [Accepted, Declined],
                    Starts = [AlmanacPress],
                    Needs = "talk to the inn keeper at Port Lee about the overdue upriver signal post",
                    Brings = host.BringOriginTalk,
                },
                new Wait(Accepted, static q => q.Answer == QuestAnswer.Yes, host.OnAccepted)
                {
                    AtFirst = false,
                    On = [QuestEvents.AskAnswered],
                    Of = static q => q.Name,
                    Opens = [DispatchDelivered, DispatchLost, GivenBack],
                    Needs = "agree to carry the Reckoning House sealed dispatch upriver",
                    Brings = host.BringAccepted,
                },
                new Wait(Declined, static q => q.Answer == QuestAnswer.No, host.OnDeclined)
                {
                    AtFirst = false,
                    On = [QuestEvents.AskAnswered],
                    Of = static q => q.Name,
                    Opens = [Accepted],
                    Needs = "turn down carrying the dispatch",
                },
                new Wait(GivenBack, q => q.Answer == QuestAnswer.GivenBack && host.IsDispatchReturned(q), host.OnGivenBack)
                {
                    AtFirst = false,
                    On = [QuestEvents.AskAnswered],
                    Of = static q => q.Name,
                    Opens = [Accepted, Declined],
                    Needs = "return the dispatch and tell the Port Lee host you cannot make the run",
                },
                new Wait(DispatchDelivered, q => q.Answer == QuestAnswer.Yes && host.IsDeliveryHandedOver(q), host.OnDispatchDelivered)
                {
                    AtFirst = false,
                    On = [QuestEvents.PlaceReached, QuestEvents.TownTalk, QuestEvents.ItemMoved],
                    Of = host.DispatchOf,
                    Opens = [WordBroughtHome],
                    Needs = "carry the Reckoning House sealed dispatch to the silent upriver settlement and hand it over",
                    Brings = host.BringDelivery,
                },
                new Wait(DispatchLost, q => q.Answer == QuestAnswer.Yes && !q.Has(DispatchDelivered) && host.IsDispatchIrrecoverablyGone(q), host.OnDispatchLost)
                {
                    AtFirst = false,
                    On = [QuestEvents.ItemMoved],
                    Of = host.DispatchOf,
                    Ends = EndDispatchLost,
                    Needs = "the sealed dispatch is destroyed or lost beyond recovery before delivery",
                },
                new Wait(WordBroughtHome, static q => q.Has(DispatchDelivered) && q.IsKnown, host.OnWordBroughtHome)
                {
                    AtFirst = false,
                    On = [QuestEvents.WordBrought],
                    Of = static q => q.Name,
                    Ends = EndSettled,
                    Needs = "return to the Port Lee host so they know the upriver signal post received the dispatch",
                    Brings = host.BringWordHome,
                },
                new Wait(AlmanacDeclined, static q => !q.Has(DispatchDelivered) && q.Answer == QuestAnswer.No, host.OnAlmanacDeclined)
                {
                    AtFirst = false,
                    On = [],
                    Ends = EndDeclined,
                    Needs = "the Reckoning House almanac went to press after you turned down the dispatch",
                },
                new Wait(AlmanacGivenBack, static q => !q.Has(DispatchDelivered) && q.Answer == QuestAnswer.GivenBack, host.OnAlmanacGivenBack)
                {
                    AtFirst = false,
                    On = [],
                    Ends = EndGivenBack,
                    Needs = "the Reckoning House almanac went to press after you handed back the dispatch",
                },
                new Wait(AlmanacMissed, static q => !q.Has(DispatchDelivered) && q.Answer is QuestAnswer.None or QuestAnswer.Later or QuestAnswer.Yes, host.OnAlmanacMissed)
                {
                    AtFirst = false,
                    On = [],
                    Ends = EndAlmanacPrinted,
                    Needs = "the Reckoning House almanac went to press before the sealed dispatch reached the upriver post",
                },
            ])
        {
            Limits =
            [
                new Limit(AlmanacPress, host.DeadlineOf, "the Reckoning House almanac goes to press then")
                {
                    Opens = [AlmanacDeclined, AlmanacGivenBack, AlmanacMissed],
                    Then = host.OnAlmanacPress,
                },
            ],
        };
    }
}
