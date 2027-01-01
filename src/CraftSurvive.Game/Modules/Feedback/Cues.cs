using System.Numerics;

namespace CraftSurvive.Game.Modules.Feedback;

/// <summary>Something that happened in play that the player should hear or see.</summary>
internal enum Cue
{
    Footstep,
    Jump,
    Land,
    HardLanding,
    Splash,
    Grip,
    Hurt,
    Swing,
    Strike,
    Defeat,
    Blast,
    Place,
    /// <summary>A built piece taken down (#9730).</summary>
    Break,
    Craft,
    Pickup,
    Discovery,
    Refused,
    Portal,
    /// <summary>A chime grazer's crest ringing (#10962), placed where it stands and heard as far as its call reaches.</summary>
    Chime,
    /// <summary>A needle-mouth's teeth clicking as it hunts (#10985), placed at its head, quicker as it nears.</summary>
    NeedleClick,
    /// <summary>A fade-ribbon's membrane fluttering as it swims (#10986), placed at its middle, quicker as it nears.</summary>
    RibbonFlutter,
    /// <summary>A gulper's throat pulsing slow and low where it hangs (#10987), heard before it is reached.</summary>
    GulperPulse,
    /// <summary>One creature bites another (#12610), and misses, hits or kills it: heard from where they fight.</summary>
    FightMiss,
    FightBite,
    FightKill,
    /// <summary>A guideline piton driven or tied off (#10173).</summary>
    LineAnchor,
    /// <summary>A fade-ribbon tugging and fraying the player's guideline (#10173).</summary>
    LineTug,
    /// <summary>The player's guideline snapping in two (#10173).</summary>
    LineSnap,
    /// <summary>The guideline secured on dry rock beyond the mist sump (#10173).</summary>
    LineSecured,
}

/// <summary>
/// One cue raised in an update: where it happened, in the session's local frame, or nowhere in
/// particular; and, when the same event should always look the same, its identity (zero when it
/// has none), optional volume scale (e.g. surface-aware footfall loudness), and optional surface name.
/// </summary>
internal readonly record struct RaisedCue(
    Cue Cue,
    Vector3? At,
    ulong Identity = 0UL,
    float VolumeScale = 1f,
    string? Surface = null);

/// <summary>
/// The cues raised this update, for the feedback module to present. Gameplay owners raise a cue
/// where they decide something happened; only the feedback module reads and clears them, and it
/// alone turns them into sound and particles.
/// </summary>
internal sealed class Cues
{
    /// <summary>The most cues kept for one update; a burst beyond it is dropped rather than queued up.</summary>
    internal const int Capacity = 32;

    private readonly List<RaisedCue> raised = [];

    internal long Dropped { get; private set; }

    internal void Raise(Cue cue) => Add(new RaisedCue(cue, null));

    internal void RaiseAt(Cue cue, Vector3 at, ulong identity = 0UL, float volumeScale = 1f, string? surface = null) =>
        Add(new RaisedCue(cue, at, identity, volumeScale, surface));

    /// <summary>Hands over this update's cues and starts the next update empty.</summary>
    internal RaisedCue[] Take()
    {
        RaisedCue[] taken = [.. raised];
        raised.Clear();
        return taken;
    }

    private void Add(RaisedCue cue)
    {
        if (raised.Count >= Capacity)
        {
            Dropped++;
            return;
        }

        raised.Add(cue);
    }
}
