using RustyWorlds.Settling;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Two-person outdoor social conversation turn driven by <see cref="RustyWorlds.Settling.Exchange"/> (#13422).</summary>
internal enum SocialExchangeTurn
{
    None,
    Speaking,
    Listening,
}

/// <summary>Semantic work repertoire move IDs produced by <see cref="RustyWorlds.Settling.AtWork"/> (#13422).</summary>
internal static class SettlingWorkMoves
{
    internal const int None = 0;
    internal const int TendCounter = 1;
    internal const int ArrangeGoods = 2;
    internal const int CheckLedger = 3;
    internal const int CraftSteady = 4;
    internal const int InspectWork = 5;
    internal const int AdjustTools = 6;
    internal const int TendGarden = 7;
    internal const int CheckSoil = 8;
    internal const int PauseAndLook = 9;
}

/// <summary>
/// Shared <see cref="RustyWorlds.Settling"/> routines (<see cref="Work"/>, <see cref="Repertoire"/>,
/// <see cref="Passage"/>, <see cref="Exchange"/>) for live anchored town residents (#13422).
/// Gives shopkeepers, artisans, gardeners, and socializing townsfolk deterministic, pause-safe settling and
/// turn-taking states that downstream animation layers (<c>MotionBank</c>) can read cleanly.
/// </summary>
internal static class WanderingSettling
{
    /// <summary>How close (m) two anchored outdoor residents stand to share a social <see cref="Exchange"/>.</summary>
    internal const float SocialExchangeRangeMetres = 3.25f;
    internal const float SocialExchangeRangeSq = SocialExchangeRangeMetres * SocialExchangeRangeMetres;

    internal static readonly Passage AnchorRestPassage = new(In: 0.7f, Out: 0.55f);

    internal static readonly Work CounterWork = new(
        new Repertoire(
            new Piece(SettlingWorkMoves.TendCounter, Lasts: 3.6f, Often: 3f, Least: 1, Most: 2)
            {
                Stops = [new Part(0f, 0.25f), new Part(0.75f, 1f)],
            },
            new Piece(SettlingWorkMoves.ArrangeGoods, Lasts: 2.8f, Often: 2f, Least: 1, Most: 2),
            new Piece(SettlingWorkMoves.CheckLedger, Lasts: 3.2f, Often: 1f, Least: 1, Most: 1)),
        Passage: new Passage(In: 0.6f, Out: 0.5f),
        Rests: 1.5f);

    internal static readonly Work CraftWork = new(
        new Repertoire(
            new Piece(SettlingWorkMoves.CraftSteady, Lasts: 3.4f, Often: 3f, Least: 1, Most: 3)
            {
                Stops = [new Part(0f, 0.2f), new Part(0.8f, 1f)],
            },
            new Piece(SettlingWorkMoves.InspectWork, Lasts: 2.4f, Often: 1.5f, Least: 1, Most: 1),
            new Piece(SettlingWorkMoves.AdjustTools, Lasts: 2.2f, Often: 1f, Least: 1, Most: 1)),
        Passage: new Passage(In: 0.8f, Out: 0.6f),
        Rests: 1.8f);

    internal static readonly Work GardenWork = new(
        new Repertoire(
            new Piece(SettlingWorkMoves.TendGarden, Lasts: 3.8f, Often: 3f, Least: 1, Most: 2)
            {
                Stops = [new Part(0f, 0.25f), new Part(0.75f, 1f)],
            },
            new Piece(SettlingWorkMoves.CheckSoil, Lasts: 2.6f, Often: 1.5f, Least: 1, Most: 1),
            new Piece(SettlingWorkMoves.PauseAndLook, Lasts: 2.0f, Often: 1f, Least: 1, Most: 1)),
        Passage: new Passage(In: 0.7f, Out: 0.6f),
        Rests: 1.5f);

    internal static readonly Exchange SocialExchange = new(Speaks: 4.5f, Rests: 0.25f);

    /// <summary>Selects the <see cref="Work"/> definition matching a resident's current activity and anchor kind, or null when not working.</summary>
    internal static Work? WorkFor(string activity, TownAnchorKind anchorKind)
    {
        if (!string.Equals(activity, "work", StringComparison.Ordinal))
            return null;

        return anchorKind switch
        {
            TownAnchorKind.Counter => CounterWork,
            TownAnchorKind.GardenSpot => GardenWork,
            TownAnchorKind.WorkPost or TownAnchorKind.Quay or TownAnchorKind.MarketSpot => CraftWork,
            _ => null,
        };
    }

    /// <summary>Whether an anchored outdoor activity invites symmetric neighbour conversation via <see cref="Exchange"/>.</summary>
    internal static bool IsSociableActivity(string activity) => activity is
        "evening-social" or "midday" or "stroll" or "morning-yard" or "errand" or "play" or "devotional";
}
