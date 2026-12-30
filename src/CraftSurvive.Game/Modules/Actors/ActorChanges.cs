namespace CraftSurvive.Game.Modules.Actors;

/// <summary>
/// What has changed about someone, as the save keeps it (#12607, #13246): the health they have left, in whole points, what they have
/// used up of themselves (#12609), until when by the world's clock, in seconds, they are afraid (#12612), and their saved per-actor
/// <c>Dice</c> and <c>Chooser</c> state (#13246). Someone who is well, has everything, fears nothing, and has untouched mind state has none of it.
/// </summary>
internal sealed record ActorChanges(int? Health, UsedUp? Used = null, double? AfraidUntil = null, MindSave? Mind = null);

/// <summary>So much of what an animal grows is used up, the last of it at a time of the world's clock, in seconds.</summary>
internal sealed record UsedUp(int Count, double At);

/// <summary>
/// Saved per-actor <c>Dice</c> state and <c>Chooser</c> commitment/reaction timers (#13246).
/// Uses only primitive types so Engine-free rule lanes (<c>tests/Wildlife</c>) can compile <see cref="ActorChanges"/> without referencing RustyWorlds.
/// </summary>
internal sealed record MindSave(
    uint DiceState,
    string? Chosen,
    double ForSeconds,
    double? LooksInSeconds,
    double[] SeesSeconds,
    string? QuarryChosen = null,
    double QuarryForSeconds = 0d,
    double? QuarryLooksInSeconds = null)
{
    internal const int MaxSeesCount = 4;

    public bool Equals(MindSave? other) =>
        other is not null
        && DiceState == other.DiceState
        && string.Equals(Chosen, other.Chosen, StringComparison.Ordinal)
        && ForSeconds.Equals(other.ForSeconds)
        && Nullable.Equals(LooksInSeconds, other.LooksInSeconds)
        && SeesSeconds.AsSpan().SequenceEqual(other.SeesSeconds)
        && string.Equals(QuarryChosen, other.QuarryChosen, StringComparison.Ordinal)
        && QuarryForSeconds.Equals(other.QuarryForSeconds)
        && Nullable.Equals(QuarryLooksInSeconds, other.QuarryLooksInSeconds);

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(DiceState);
        hash.Add(Chosen, StringComparer.Ordinal);
        hash.Add(ForSeconds);
        hash.Add(LooksInSeconds);
        for (int i = 0; i < SeesSeconds.Length; i++) hash.Add(SeesSeconds[i]);
        hash.Add(QuarryChosen, StringComparer.Ordinal);
        hash.Add(QuarryForSeconds);
        hash.Add(QuarryLooksInSeconds);
        return hash.ToHashCode();
    }
}

/// <summary>Part attached to a live actor so <see cref="GameActors"/> can persist its <see cref="MindSave"/> cleanly (#13246).</summary>
internal interface IMindPersistence
{
    MindSave? CaptureMindSave();
}
