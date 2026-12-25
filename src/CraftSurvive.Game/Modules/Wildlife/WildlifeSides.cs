using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Wildlife;

/// <summary>
/// Which animals fight one another (#12610), as settled with Patch: what lives in caves and what bites in ruins, wherever
/// they meet. Those that tend a ruin and its fixtures want only the player, and are left alone. What swims the mist and every
/// animal above ground take no side either.
/// </summary>
internal static class WildlifeSides
{
    internal const string Cave = "cave life", Ruin = "ruin life";

    /// <summary>What one side thinks of another. A side has no quarrel with its own.</summary>
    internal static Attitude Between(string one, string other) => one == other ? Attitude.Neutral : Attitude.Hostile;

    /// <summary>The side a kind fights on, or null for one that takes no side.</summary>
    internal static string? Of(WildlifeCatalog catalog, WildlifeKind kind)
    {
        if (kind.Hunt is not { Tends: false, Fixture: null, Fog: null }) return null;
        if (kind.Cave is not null) return Cave;
        return catalog.RuinLife.Kinds.Any(ruin => ruin.Kind == kind.Id || BroodOf(catalog.Kind(ruin.Kind)) == kind.Id) ? Ruin : null;
    }

    /// <summary>What hatches from a bearer or a vessel.</summary>
    private static string? BroodOf(WildlifeKind kind) => (kind.Hunt?.Brood ?? kind.Hunt?.Fixture?.Brood)?.Kind;
}
