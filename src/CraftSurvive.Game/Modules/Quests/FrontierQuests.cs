using System.Globalization;
using CraftSurvive.Game.Modules.Sky;
using RustyWorlds.Questing;

namespace CraftSurvive.Game.Modules.Quests;

/// <summary>
/// Event names told to <see cref="RustyWorlds.Questing.Quests.Tell"/> across Wandering (#13247).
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

/// <summary>What the traveller has answered to a frontier ask (#13247).</summary>
internal enum FrontierAskAnswer : byte
{
    None = 0,
    Later = 1,
    Yes = 2,
    No = 3,
    GivenBack = 4,
}

/// <summary>Persisted per-quest frontier ask metadata pairing a <see cref="Quest"/> with its places, people, and followed dispatch (#13247).</summary>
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
    FrontierAskAnswer Answer,
    double? AnsweredAtSeconds,
    bool DeliveryHandedOver,
    bool AskerInformed);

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
    bool IsTalkingToOriginKeeper(Quest quest);
    bool HasAnswer(Quest quest, FrontierAskAnswer answer);
    double DeadlineOf(Quest quest);
    bool IsDeliveryHandedOver(Quest quest);
    bool IsDispatchReturned(Quest quest);
    bool IsDispatchIrrecoverablyGone(Quest quest);
    bool IsAskerInformed(Quest quest);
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
    void OnAlmanacMissed(Quest quest);
}

/// <summary>
/// Wandering's first event-driven frontier ask (<c>wiki/wandering-years/towns-and-explorers.md</c>, #13247):
/// an upriver settlement's quay signal mast has missed two almanac reckonings, and the host at Port Lee holds a
/// Reckoning House sealed dispatch (<see cref="Inventory.ItemCatalog.MapCase"/>, tracked in <see cref="RustyWorlds.Containers.Histories"/>)
/// bound for that settlement before the Reckoning House almanac goes to press.
/// <para>
/// Follows Rusty Worlds' settled rules (<c>docs/quests.md</c>):
/// <list type="bullet">
/// <item>Event-driven waits only (<see cref="QuestEvents"/>); no town maintenance checklists or radiant kill/collect chores.</item>
/// <item><em>What counts is when it was done</em>: the <see cref="Limit"/> (<c>almanac-press</c>) opens <c>almanac-missed</c> rather than
/// unconditionally ending the ask, so delivering the dispatch on time lets the traveller report back and settle after the press date.</item>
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

    /// <summary>Builds the provenance name for a quest's Reckoning House sealed dispatch.</summary>
    internal static string DispatchNameFor(string questName)
    {
        if (string.IsNullOrWhiteSpace(questName)) return BaseDispatchName;
        int comma = questName.LastIndexOf(',');
        if (comma >= 0 && int.TryParse(questName[(comma + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) && num > 1)
            return string.Create(CultureInfo.InvariantCulture, $"{BaseDispatchName} #{num}");
        return BaseDispatchName;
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
                    Opens = [Accepted, Declined],
                    Starts = [AlmanacPress],
                    Needs = "talk to the inn keeper at Port Lee about the overdue upriver signal post",
                    Brings = host.BringOriginTalk,
                },
                new Wait(Accepted, q => host.HasAnswer(q, FrontierAskAnswer.Yes), host.OnAccepted)
                {
                    AtFirst = false,
                    On = [QuestEvents.AskAnswered],
                    Opens = [DispatchDelivered, DispatchLost, GivenBack],
                    Needs = "agree to carry the Reckoning House sealed dispatch upriver",
                    Brings = host.BringAccepted,
                },
                new Wait(Declined, q => !q.Has(Accepted) && host.HasAnswer(q, FrontierAskAnswer.No), host.OnDeclined)
                {
                    AtFirst = false,
                    On = [QuestEvents.AskAnswered],
                    Ends = EndDeclined,
                    Needs = "turn down carrying the dispatch",
                },
                new Wait(GivenBack, q => host.HasAnswer(q, FrontierAskAnswer.GivenBack) && host.IsDispatchReturned(q), host.OnGivenBack)
                {
                    AtFirst = false,
                    On = [QuestEvents.AskAnswered],
                    Ends = EndGivenBack,
                    Needs = "return the dispatch and tell the Port Lee host you cannot make the run",
                },
                new Wait(DispatchDelivered, host.IsDeliveryHandedOver, host.OnDispatchDelivered)
                {
                    AtFirst = false,
                    On = [QuestEvents.PlaceReached, QuestEvents.TownTalk, QuestEvents.ItemMoved],
                    Opens = [WordBroughtHome],
                    Needs = "carry the Reckoning House sealed dispatch to the silent upriver settlement and hand it over",
                    Brings = host.BringDelivery,
                },
                new Wait(DispatchLost, q => !q.Has(DispatchDelivered) && host.IsDispatchIrrecoverablyGone(q), host.OnDispatchLost)
                {
                    AtFirst = false,
                    On = [QuestEvents.ItemMoved],
                    Ends = EndDispatchLost,
                    Needs = "the sealed dispatch is destroyed or lost beyond recovery before delivery",
                },
                new Wait(WordBroughtHome, host.IsAskerInformed, host.OnWordBroughtHome)
                {
                    AtFirst = false,
                    On = [QuestEvents.WordBrought, QuestEvents.TownTalk],
                    Ends = EndSettled,
                    Needs = "return to the Port Lee host so they know the upriver signal post received the dispatch",
                    Brings = host.BringWordHome,
                },
                new Wait(AlmanacMissed, static q => !q.Has(DispatchDelivered), host.OnAlmanacMissed)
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
                    Opens = [AlmanacMissed],
                    Then = host.OnAlmanacPress,
                },
            ],
        };
    }
}
