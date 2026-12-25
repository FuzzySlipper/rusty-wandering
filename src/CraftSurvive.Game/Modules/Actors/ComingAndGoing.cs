using Rusty.Engine.Entities;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Actors;

/// <summary>How the game has someone come, stand and go by Rusty Worlds' roster (#12607, #12611): herds, hunters and townspeople alike.</summary>
internal static class ComingAndGoing
{
    /// <summary>Someone who walks is stood where they have got to each time they are this much further on.</summary>
    internal const float StandEveryMetres = 0.5f;

    /// <summary>These come now, each as they are by today, to where somebody has found a place for them.</summary>
    internal static Actor[] Call(this Roster roster, Ledger ledger, string place, IReadOnlyCollection<Placing> there)
    {
        roster.Belong(place, there);
        roster.Step(roster.Now);
        return [.. there.Select(one => roster.TryGet(ledger.Know(one.Who), out Actor? actor) ? actor
            : throw new InvalidOperationException($"{one.Who.Name}/{one.Who.Seed} was called and didn't come"))];
    }

    /// <summary>These go home now, each as they are, and may be called again at once.</summary>
    internal static void SendHome(this Roster roster, IReadOnlyCollection<ActorId> those)
    {
        if (those.Count == 0) return;
        foreach (ActorId who in those) roster.Send(who, null);
        roster.Step(roster.Now);
    }
}
