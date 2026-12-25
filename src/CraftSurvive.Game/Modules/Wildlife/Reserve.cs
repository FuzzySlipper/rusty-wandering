using CraftSurvive.Game.Modules.Actors;

namespace CraftSurvive.Game.Modules.Wildlife;

/// <summary>
/// What an animal uses up of itself and grows back (#12609): a bearer's pods, a vessel's vessels, a mender's membrane, a
/// sifter's spores, a grazer's breath to ring with, a carrier's thirst. All of it is back a while after the last was used, by
/// the world's clock: so it also grows while the player sleeps or travels, and the save keeps what is still missing.
/// </summary>
/// <param name="growsBackSeconds">How long after the last use all of it is back.</param>
/// <param name="used">What was used up when the animal was last seen.</param>
internal sealed class Reserve(double growsBackSeconds, UsedUp? used = null)
{
    /// <summary>The clock's days and fractions come back as seconds with an error far below this: times are told apart to a microsecond.</summary>
    private const int Decimals = 6;

    private double last = used?.At ?? 0;

    /// <summary>How much of it is used up.</summary>
    internal int Used { get; private set; } = used?.Count ?? 0;

    /// <summary>How long ago the last of it was used, or null if none is missing.</summary>
    internal double? Since(double now) => Used > 0 ? Math.Round(now - last, Decimals) : null;

    internal void Use(double now)
    {
        GrowBack(now);
        Used++;
        last = now;
    }

    /// <summary>Whether all of it is there, once what is due has grown back.</summary>
    internal bool GrowBack(double now)
    {
        if (Since(now) < growsBackSeconds) return false;
        Used = 0;
        return true;
    }

    /// <summary>What is still missing, for the save; nothing once it is due to be back.</summary>
    internal UsedUp? Missing(double now) => Since(now) < growsBackSeconds ? new UsedUp(Used, last) : null;
}
