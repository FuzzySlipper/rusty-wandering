using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Audio;

/// <summary>
/// Product-facing owner of contextual music: opens the catalog and optional <c>music.rpak</c>
/// container, advances the <see cref="MusicDirector"/> on host time, and reloads safely if
/// <c>content/game/music/catalog.json</c> hot-reloads during <c>rusty dev</c>.
/// </summary>
internal sealed class MusicSystem : IDisposable
{
    private const double MaximumStepSeconds = 0.25;

    private readonly IEngineContext engine;
    private readonly IMusicTrackSource? source;
    private MusicCatalog catalog;
    private MusicDirector director;

    internal MusicSystem(IEngineContext engine, ProductContent content)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        ArgumentNullException.ThrowIfNull(content);
        catalog = MusicCatalog.Read(content);
        source = MusicBundle.TryOpen(content, engine.Diagnostics);
        director = new MusicDirector(catalog, source, new EngineMusicVoiceSink(engine.Audio, source));
    }

    internal MusicThresholds Thresholds => catalog.Thresholds;

    internal void Present(double hostElapsedSeconds, MusicPlace place, bool ducked)
    {
        double clamped = Math.Clamp(hostElapsedSeconds, 0d, MaximumStepSeconds);
        director.Update(clamped, place, ducked);
    }

    internal void Reload(ProductContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        MusicCatalog updated = MusicCatalog.Read(content);
        director.Dispose();
        catalog = updated;
        director = new MusicDirector(catalog, source, new EngineMusicVoiceSink(engine.Audio, source));
    }

    internal string Readout() => director.Readout();

    internal string Skip() => director.Skip()
        ? $"skipped -> {director.CurrentTrackId ?? "none"} ({director.CurrentBucketId ?? "none"})"
        : "skip refused: no active playable bucket";

    internal string Force(string target)
    {
        if (string.IsNullOrWhiteSpace(target) || string.Equals(target, "clear", StringComparison.OrdinalIgnoreCase))
        {
            director.ClearForce();
            return "music force cleared";
        }
        if (catalog.Buckets.ContainsKey(target))
        {
            return director.ForceBucket(target)
                ? $"forced bucket '{target}' -> {director.CurrentTrackId ?? "silent"}"
                : $"refused bucket '{target}'";
        }
        if (catalog.Tracks.ContainsKey(target))
        {
            return director.ForceTrack(target)
                ? $"forced track '{target}'"
                : $"track '{target}' is not playable in {MusicBundle.ContainerName}";
        }
        return $"refused: '{target}' is not a bucket or track id";
    }

    internal string Cue(string target)
    {
        if (string.IsNullOrWhiteSpace(target) || string.Equals(target, "resume", StringComparison.OrdinalIgnoreCase))
        {
            director.Resume();
            return $"resumed -> {director.CurrentBucketId ?? "none"}";
        }
        return director.Cue(target)
            ? $"cue '{target}' started"
            : $"refused: track '{target}' is missing or unplayable";
    }

    public void Dispose()
    {
        director.Dispose();
        source?.Dispose();
    }
}
