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
/// Saved per-actor <c>Dice</c> state, <c>Chooser</c> commitment/reaction timers (#13246), and optional <c>Courage</c> state (#13266).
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
    double? QuarryLooksInSeconds = null,
    CourageSave? Courage = null)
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
        && Nullable.Equals(QuarryLooksInSeconds, other.QuarryLooksInSeconds)
        && Equals(Courage, other.Courage);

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
        hash.Add(Courage);
        return hash.ToHashCode();
    }
}

/// <summary>Pending pack-loss sighting waiting out reaction delay (<c>RustyWorlds.Actors.LossToCome</c>, #13266).</summary>
internal readonly record struct SavedLossToCome(byte Loss, double InSeconds);

/// <summary>Pending packmate actor loss timer waiting out reaction delay so reloads never double-count (#13266).</summary>
internal readonly record struct SavedPendingPackLoss(ulong ActorId, double InSeconds);

/// <summary>Active fading <c>Feelings</c> fear cause persisted alongside a creature's <c>Courage</c> (#13266).</summary>
internal sealed record SavedFearCause(string Toward, string What, double SinceSeconds, double Fear, double FadesSeconds);

/// <summary>
/// Saved per-actor <c>RustyWorlds.Actors.Courage</c> heart state, observed pack losses, rally count,
/// active <c>Feelings</c> fear causes, and fleeing origin (#13266). Primitive-only for Engine-free test lanes.
/// </summary>
internal sealed record CourageSave(
    byte Heart,
    double ForSeconds,
    float? Sum,
    int Broke,
    bool FightsOn,
    double SafeSeconds,
    int[] Seen,
    SavedLossToCome[] Coming,
    double LookInSeconds = 0d,
    ulong[]? KnownLostActors = null,
    SavedPendingPackLoss[]? PendingLostActors = null,
    SavedFearCause[]? FearCauses = null,
    float? FleeFromX = null,
    float? FleeFromZ = null)
{
    internal const byte HeartSteady = 0;
    internal const byte HeartWavering = 1;
    internal const byte HeartBroken = 2;
    internal const byte MaxHeartValue = HeartBroken;
    internal const byte MaxLossValue = 2;
    internal const int LossKindCount = 3;
    internal const int MaxComingCount = 16;
    internal const int MaxKnownLostCount = 32;
    internal const int MaxPendingLostCount = 16;
    internal const int MaxFearCauseCount = 8;

    public bool Equals(CourageSave? other) =>
        other is not null
        && Heart == other.Heart
        && ForSeconds.Equals(other.ForSeconds)
        && Nullable.Equals(Sum, other.Sum)
        && Broke == other.Broke
        && FightsOn == other.FightsOn
        && SafeSeconds.Equals(other.SafeSeconds)
        && Seen.AsSpan().SequenceEqual(other.Seen)
        && Coming.AsSpan().SequenceEqual(other.Coming)
        && LookInSeconds.Equals(other.LookInSeconds)
        && (KnownLostActors ?? []).AsSpan().SequenceEqual(other.KnownLostActors ?? [])
        && (PendingLostActors ?? []).AsSpan().SequenceEqual(other.PendingLostActors ?? [])
        && (FearCauses ?? []).AsSpan().SequenceEqual(other.FearCauses ?? [])
        && Nullable.Equals(FleeFromX, other.FleeFromX)
        && Nullable.Equals(FleeFromZ, other.FleeFromZ);

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Heart);
        hash.Add(ForSeconds);
        hash.Add(Sum);
        hash.Add(Broke);
        hash.Add(FightsOn);
        hash.Add(SafeSeconds);
        for (int i = 0; i < Seen.Length; i++) hash.Add(Seen[i]);
        for (int i = 0; i < Coming.Length; i++) hash.Add(Coming[i]);
        hash.Add(LookInSeconds);
        if (KnownLostActors is not null)
            for (int i = 0; i < KnownLostActors.Length; i++) hash.Add(KnownLostActors[i]);
        if (PendingLostActors is not null)
            for (int i = 0; i < PendingLostActors.Length; i++) hash.Add(PendingLostActors[i]);
        if (FearCauses is not null)
            for (int i = 0; i < FearCauses.Length; i++) hash.Add(FearCauses[i]);
        hash.Add(FleeFromX);
        hash.Add(FleeFromZ);
        return hash.ToHashCode();
    }
}

/// <summary>Part attached to a live actor so <see cref="GameActors"/> can persist its <see cref="MindSave"/> cleanly (#13246).</summary>
internal interface IMindPersistence
{
    MindSave? CaptureMindSave();
}
