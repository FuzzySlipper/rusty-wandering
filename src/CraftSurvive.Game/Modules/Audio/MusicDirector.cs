using System.Globalization;
using System.Numerics;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Audio;

internal interface IMusicClipHandle : IDisposable { }

internal interface IMusicVoiceHandle : IDisposable
{
    void SetVolume(float volume);
}

internal interface IMusicVoiceSink
{
    IMusicClipHandle? OpenClip(string file);
    IMusicVoiceHandle? CreateVoice(IMusicClipHandle clip, float volume, bool looping);
    uint ActiveVoices { get; }
}

internal sealed class EngineMusicVoiceSink : IMusicVoiceSink
{
    private readonly IAudioService audio;
    private readonly IMusicTrackSource? source;

    internal EngineMusicVoiceSink(IAudioService audio, IMusicTrackSource? source)
    {
        this.audio = audio ?? throw new ArgumentNullException(nameof(audio));
        this.source = source;
    }

    internal long Refused { get; private set; }
    internal string LastFailure { get; private set; } = "none";

    public uint ActiveVoices
    {
        get
        {
            try { return audio.Read().ActiveVoices; }
            catch (EngineCallException error) { RecordFailure(error); return 0; }
        }
    }

    public IMusicClipHandle? OpenClip(string file)
    {
        if (source is null) return null;
        try
        {
            AudioClip? clip = source.OpenClip(audio, file);
            return clip is null ? null : new EngineClipHandle(clip);
        }
        catch (EngineCallException error)
        {
            RecordFailure(error);
            return null;
        }
    }

    public IMusicVoiceHandle? CreateVoice(IMusicClipHandle clip, float volume, bool looping)
    {
        if (clip is not EngineClipHandle engineClip) return null;
        try
        {
            AudioSourceDescriptor descriptor = new(
                engineClip.Clip,
                AudioBus.Music,
                Math.Clamp(volume, 0f, 1f),
                1.0f,
                looping,
                0.0f,
                1.0f,
                AudioRolloff.Linear,
                0.0f,
                AudioEmitterKind.Global2d,
                Vector3.Zero,
                0UL,
                Vector3.Zero);
            AudioVoice voice = audio.CreateVoice(descriptor);
            return new EngineVoiceHandle(audio, voice, descriptor, RecordFailure);
        }
        catch (EngineCallException error)
        {
            RecordFailure(error);
            return null;
        }
    }

    private void RecordFailure(EngineCallException error)
    {
        Refused++;
        LastFailure = error.Message;
    }

    private sealed class EngineClipHandle(AudioClip clip) : IMusicClipHandle
    {
        internal AudioClip Clip { get; } = clip;
        public void Dispose() => Clip.Dispose();
    }

    private sealed class EngineVoiceHandle(
        IAudioService audio,
        AudioVoice voice,
        AudioSourceDescriptor descriptor,
        Action<EngineCallException> onFailure) : IMusicVoiceHandle
    {
        private AudioSourceDescriptor current = descriptor;

        public void SetVolume(float volume)
        {
            float clamped = Math.Clamp(volume, 0f, 1f);
            if (clamped == current.Volume) return;
            AudioSourceDescriptor next = current with { Volume = clamped };
            try
            {
                audio.UpdateVoice(new AudioVoiceUpdateRequest(voice, next));
                current = next;
            }
            catch (EngineCallException error)
            {
                onFailure(error);
            }
        }

        public void Dispose() => voice.Dispose();
    }
}

/// <summary>
/// Owns contextual music playback on <see cref="AudioBus.Music"/>: dwell hysteresis across borders,
/// two-voice crossfades with immediate outgoing voice and clip disposal, configurable playlist gaps
/// and shuffle/site-seeded rotation, conversation ducking, and temporary cue interrupt/resume.
/// </summary>
internal sealed class MusicDirector : IDisposable
{
    private const float LevelEpsilon = 0.002f;
    private const double DuckRampSeconds = 0.35;

    private sealed class PlayingSlot(
        string trackId,
        MusicTrack track,
        IMusicVoiceHandle voice,
        float trackGain,
        bool looping)
    {
        internal string TrackId { get; } = trackId;
        internal MusicTrack Track { get; } = track;
        internal IMusicVoiceHandle Voice { get; } = voice;
        internal float TrackGain { get; } = trackGain;
        internal bool Looping { get; } = looping;
        internal float FadeWeight { get; set; }
        internal float AppliedVolume { get; set; }
        internal double ElapsedSeconds { get; set; }
    }

    private sealed class RetainedClip(IMusicClipHandle handle)
    {
        internal IMusicClipHandle Handle { get; } = handle;
        internal int RefCount { get; set; }
    }

    private readonly MusicCatalog catalog;
    private readonly IMusicTrackSource? source;
    private readonly IMusicVoiceSink sink;
    private readonly Func<double> nextUnitRandom;
    private readonly Dictionary<string, RetainedClip> retainedClips = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<string>> shuffleBags = new(StringComparer.Ordinal);
    private readonly Dictionary<(string BucketId, long SiteSeed), Queue<string>> siteBags = [];
    private readonly Dictionary<(string BucketId, long SiteSeed), int> siteCycles = [];
    private readonly Dictionary<string, string> lastTrackByBucket = new(StringComparer.Ordinal);

    private PlayingSlot? active;
    private PlayingSlot? fadingOut;
    private string? currentBucketId;
    private long currentSiteSeed;
    private string? pendingBucketId;
    private double pendingSeconds;
    private double gapRemaining;
    private bool inGap;
    private bool initialized;
    private bool disposed;
    private float duckGain = 1f;

    private string? cueTrackId;
    private string? interruptedBucketId;
    private long interruptedSiteSeed;
    private string? forcedBucketId;
    private string? forcedTrackId;
    private MusicResolution lastResolution;

    internal MusicDirector(
        MusicCatalog catalog,
        IMusicTrackSource? source,
        IMusicVoiceSink sink,
        Func<double>? nextUnitRandom = null)
    {
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.source = source;
        this.sink = sink ?? throw new ArgumentNullException(nameof(sink));
        this.nextUnitRandom = nextUnitRandom ?? Random.Shared.NextDouble;
    }

    internal string? CurrentBucketId => currentBucketId;
    internal string? CurrentTrackId => active?.TrackId;
    internal bool InGap => inGap;
    internal double GapRemainingSeconds => gapRemaining;
    internal int RetainedClipCount => retainedClips.Count;

    internal void Update(double elapsedSeconds, MusicPlace place, bool ducked)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        double dt = Math.Max(0, elapsedSeconds);

        StepDucking(dt, ducked);
        StepCrossfades(dt);
        StepActivePlayback(dt);

        if (forcedTrackId is not null)
        {
            EnsureForcedTrack();
            return;
        }

        if (cueTrackId is not null)
            return;

        MusicResolution resolution = forcedBucketId is not null
            ? ResolveForcedBucket(forcedBucketId)
            : MusicResolver.Resolve(catalog, place, BucketHasPlayableTrack);
        lastResolution = resolution;

        string? desiredBucket = resolution.EffectiveBucketId;
        if (!initialized)
        {
            initialized = true;
            if (desiredBucket is not null)
                CommitBucket(desiredBucket, place.SiteSeed);
            return;
        }

        if (string.Equals(desiredBucket, currentBucketId, StringComparison.Ordinal))
        {
            currentSiteSeed = place.SiteSeed;
            pendingBucketId = null;
            pendingSeconds = 0;
            return;
        }

        if (!string.Equals(desiredBucket, pendingBucketId, StringComparison.Ordinal))
        {
            pendingBucketId = desiredBucket;
            pendingSeconds = 0;
        }

        double dwell = resolution.IsDiscreteChange
            ? catalog.Defaults.DiscreteDwellSeconds
            : catalog.Defaults.EnvironmentalDwellSeconds;
        pendingSeconds += dt;
        if (pendingSeconds >= dwell)
        {
            pendingBucketId = null;
            pendingSeconds = 0;
            CommitBucket(desiredBucket, place.SiteSeed);
        }
    }

    internal bool Skip(long? siteSeed = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (currentBucketId is null || !catalog.Buckets.ContainsKey(currentBucketId))
            return false;

        if (siteSeed.HasValue)
            currentSiteSeed = siteSeed.Value;

        inGap = false;
        gapRemaining = 0;
        return StartNextTrackInBucket(currentBucketId, currentSiteSeed);
    }

    internal bool ForceBucket(string bucketId, long siteSeed = 0)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!catalog.Buckets.ContainsKey(bucketId))
            return false;

        forcedTrackId = null;
        forcedBucketId = bucketId;
        pendingBucketId = null;
        pendingSeconds = 0;
        MusicResolution resolved = ResolveForcedBucket(bucketId);
        lastResolution = resolved;
        CommitBucket(resolved.EffectiveBucketId, siteSeed);
        return true;
    }

    internal bool ForceTrack(string trackId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!catalog.Tracks.ContainsKey(trackId))
            return false;

        forcedBucketId = null;
        forcedTrackId = trackId;
        pendingBucketId = null;
        pendingSeconds = 0;
        inGap = false;
        gapRemaining = 0;
        StartTrack(trackId, catalog.Tracks[trackId].Loopable);
        return true;
    }

    internal void ClearForce()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        forcedBucketId = null;
        forcedTrackId = null;
    }

    internal bool Cue(string trackId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!catalog.Tracks.ContainsKey(trackId))
            return false;

        string? priorBucket = cueTrackId is null ? currentBucketId : interruptedBucketId;
        long priorSeed = cueTrackId is null ? currentSiteSeed : interruptedSiteSeed;
        bool loopable = catalog.Tracks[trackId].Loopable;
        if (!StartTrack(trackId, loopable))
            return false;

        interruptedBucketId = priorBucket;
        interruptedSiteSeed = priorSeed;
        cueTrackId = trackId;
        inGap = false;
        gapRemaining = 0;
        return true;
    }

    internal void Resume(long? siteSeed = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (cueTrackId is null)
            return;

        cueTrackId = null;
        string? restore = interruptedBucketId;
        long restoreSeed = siteSeed ?? interruptedSiteSeed;
        interruptedBucketId = null;
        interruptedSiteSeed = 0;
        CommitBucket(restore, restoreSeed, forceTransition: true);
    }

    internal string Readout()
    {
        string state = cueTrackId is not null ? "cue"
            : forcedTrackId is not null ? "forced-track"
            : forcedBucketId is not null ? "forced-bucket"
            : active is not null ? "playing"
            : inGap ? "gap"
            : "silent";
        string track = active?.TrackId ?? "none";
        float gain = active?.AppliedVolume ?? 0f;
        double elapsed = active?.ElapsedSeconds ?? 0d;
        string containerStatus = source?.Status ?? "absent";
        return string.Create(CultureInfo.InvariantCulture,
            $"container={containerStatus};state={state};desired={lastResolution.DesiredBucketId};effective={currentBucketId ?? "none"};" +
            $"track={track};gain={gain:F3};duck={duckGain:F2};elapsed={elapsed:F1};gap={gapRemaining:F1};" +
            $"pending={pendingBucketId ?? "none"}@{pendingSeconds:F1};clips={retainedClips.Count};voices={sink.ActiveVoices}");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        RetireSlotImmediately(ref active);
        RetireSlotImmediately(ref fadingOut);
        foreach (RetainedClip clip in retainedClips.Values)
            clip.Handle.Dispose();
        retainedClips.Clear();
    }

    private bool BucketHasPlayableTrack(string bucketId)
    {
        if (source is null || !source.Available) return false;
        if (!catalog.Buckets.TryGetValue(bucketId, out MusicBucket? bucket)) return false;
        foreach (string trackId in bucket.Tracks)
        {
            if (catalog.Tracks.TryGetValue(trackId, out MusicTrack? track) && source.CanPlay(track.File))
                return true;
        }
        return false;
    }

    private MusicResolution ResolveForcedBucket(string bucketId)
    {
        if (!catalog.Buckets.TryGetValue(bucketId, out MusicBucket? cursor))
            return new MusicResolution(bucketId, null, true, [bucketId]);

        List<string> tried = [];
        while (cursor is not null)
        {
            tried.Add(cursor.Id);
            if (BucketHasPlayableTrack(cursor.Id))
                return new MusicResolution(bucketId, cursor.Id, true, tried);
            cursor = cursor.Fallback is not null && catalog.Buckets.TryGetValue(cursor.Fallback, out MusicBucket? fb) ? fb : null;
        }
        return new MusicResolution(bucketId, null, true, tried);
    }

    private void EnsureForcedTrack()
    {
        if (forcedTrackId is null) return;
        if (active is null || !string.Equals(active.TrackId, forcedTrackId, StringComparison.Ordinal))
            StartTrack(forcedTrackId, catalog.Tracks[forcedTrackId].Loopable);
    }

    private void CommitBucket(string? bucketId, long siteSeed, bool forceTransition = false)
    {
        if (!forceTransition
            && string.Equals(currentBucketId, bucketId, StringComparison.Ordinal)
            && (active is not null || inGap || bucketId is null))
            return;

        currentBucketId = bucketId;
        currentSiteSeed = siteSeed;
        inGap = false;
        gapRemaining = 0;

        if (bucketId is null)
        {
            MoveActiveToFadeOut();
            return;
        }

        if (!StartNextTrackInBucket(bucketId, siteSeed, allowReuseActive: !forceTransition))
        {
            MoveActiveToFadeOut();
        }
    }

    private bool StartNextTrackInBucket(string bucketId, long siteSeed, bool allowReuseActive = true)
    {
        if (!catalog.Buckets.TryGetValue(bucketId, out MusicBucket? bucket) || source is null || !source.Available)
            return false;

        List<string> playable = [];
        foreach (string trackId in bucket.Tracks)
        {
            if (catalog.Tracks.TryGetValue(trackId, out MusicTrack? t) && source.CanPlay(t.File))
                playable.Add(trackId);
        }

        if (playable.Count == 0)
            return false;

        string chosen = ChooseTrack(bucket, playable, siteSeed);
        bool looping = bucket.EffectiveMode(catalog.Defaults) == MusicPlayMode.Loop;
        if (allowReuseActive
            && active is not null
            && string.Equals(active.TrackId, chosen, StringComparison.Ordinal)
            && active.Looping == looping
            && playable.Count == 1)
            return true;

        return StartTrack(chosen, looping);
    }

    private string ChooseTrack(MusicBucket bucket, List<string> playable, long siteSeed)
    {
        if (playable.Count == 1)
        {
            lastTrackByBucket[bucket.Id] = playable[0];
            return playable[0];
        }

        HashSet<string> playableSet = new(playable, StringComparer.Ordinal);
        string? avoidFirst = lastTrackByBucket.GetValueOrDefault(bucket.Id);

        if (bucket.EffectivePick(catalog.Defaults) == MusicPickStrategy.SiteSeeded)
        {
            (string BucketId, long SiteSeed) key = (bucket.Id, siteSeed);
            if (!siteBags.TryGetValue(key, out Queue<string>? siteBag))
            {
                siteBag = new Queue<string>();
                siteBags[key] = siteBag;
            }

            string? chosen = DequeueValid(siteBag, playableSet);
            if (chosen is null)
            {
                int cycle = siteCycles.GetValueOrDefault(key);
                siteCycles[key] = cycle + 1;
                ulong state = SeedState(bucket.Id, siteSeed, cycle);
                siteBag = BuildBag(playable, avoidFirst, () => NextSeededUnit(ref state));
                siteBags[key] = siteBag;
                chosen = siteBag.Dequeue();
            }

            lastTrackByBucket[bucket.Id] = chosen;
            return chosen;
        }

        if (!shuffleBags.TryGetValue(bucket.Id, out Queue<string>? bag))
        {
            bag = new Queue<string>();
            shuffleBags[bucket.Id] = bag;
        }

        string? next = DequeueValid(bag, playableSet);
        if (next is null)
        {
            bag = BuildBag(playable, avoidFirst, nextUnitRandom);
            shuffleBags[bucket.Id] = bag;
            next = bag.Dequeue();
        }

        lastTrackByBucket[bucket.Id] = next;
        return next;
    }

    private static string? DequeueValid(Queue<string> bag, HashSet<string> valid)
    {
        while (bag.Count > 0)
        {
            string candidate = bag.Dequeue();
            if (valid.Contains(candidate))
                return candidate;
        }
        return null;
    }

    private static Queue<string> BuildBag(List<string> playable, string? avoidFirst, Func<double> nextRandom)
    {
        List<string> items = [.. playable];
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = (int)Math.Floor(Math.Clamp(nextRandom(), 0d, 0.999999d) * (i + 1));
            (items[i], items[j]) = (items[j], items[i]);
        }

        if (items.Count > 1 && string.Equals(items[0], avoidFirst, StringComparison.Ordinal))
        {
            (items[0], items[^1]) = (items[^1], items[0]);
        }

        return new Queue<string>(items);
    }

    private bool StartTrack(string trackId, bool looping)
    {
        if (source is null || !source.Available || !catalog.Tracks.TryGetValue(trackId, out MusicTrack? track))
            return false;

        IMusicClipHandle? clip = RetainClip(track.File);
        if (clip is null)
            return false;

        MoveActiveToFadeOut();
        float initialFade = catalog.Defaults.FadeSeconds <= 0 ? 1f : 0f;
        float trackGain = TrackLinearGain(track.GainDb);
        float initialVolume = ComputeVolume(trackGain, initialFade);

        IMusicVoiceHandle? voice = sink.CreateVoice(clip, initialVolume, looping);
        if (voice is null)
        {
            ReleaseClip(track.File);
            return false;
        }

        active = new PlayingSlot(trackId, track, voice, trackGain, looping)
        {
            FadeWeight = initialFade,
            AppliedVolume = initialVolume,
        };
        return true;
    }

    private void StepDucking(double dt, bool ducked)
    {
        float target = ducked ? catalog.Defaults.DuckGain : 1f;
        if (Math.Abs(duckGain - target) <= LevelEpsilon)
        {
            duckGain = target;
            return;
        }

        float step = (float)(dt / DuckRampSeconds);
        duckGain = duckGain < target
            ? Math.Min(target, duckGain + step)
            : Math.Max(target, duckGain - step);
    }

    private void StepCrossfades(double dt)
    {
        double fadeSeconds = catalog.Defaults.FadeSeconds;
        float fadeStep = fadeSeconds > 0 ? (float)(dt / fadeSeconds) : 1f;

        if (fadingOut is not null)
        {
            fadingOut.FadeWeight = Math.Max(0f, fadingOut.FadeWeight - fadeStep);
            if (fadingOut.FadeWeight <= 0f)
            {
                RetireSlotImmediately(ref fadingOut);
            }
            else
            {
                ApplySlotVolume(fadingOut);
            }
        }

        if (active is not null)
        {
            active.FadeWeight = Math.Min(1f, active.FadeWeight + fadeStep);
            ApplySlotVolume(active);
        }
    }

    private void StepActivePlayback(double dt)
    {
        if (active is not null)
        {
            active.ElapsedSeconds += dt;
            if (!active.Looping && active.ElapsedSeconds >= active.Track.DurationSeconds)
            {
                if (cueTrackId is not null)
                {
                    RetireSlotImmediately(ref active);
                    Resume();
                    return;
                }

                MoveActiveToFadeOut();
                EnterGapOrNextTrack();
            }
            return;
        }

        if (inGap)
        {
            gapRemaining -= dt;
            if (gapRemaining <= 0)
            {
                inGap = false;
                gapRemaining = 0;
                if (currentBucketId is not null)
                    StartNextTrackInBucket(currentBucketId, currentSiteSeed);
            }
        }
    }

    private void EnterGapOrNextTrack()
    {
        if (currentBucketId is null || !catalog.Buckets.TryGetValue(currentBucketId, out MusicBucket? bucket))
            return;

        double minGap = bucket.EffectiveGapMin(catalog.Defaults);
        double maxGap = bucket.EffectiveGapMax(catalog.Defaults);
        if (maxGap > 0)
        {
            double span = Math.Max(0d, maxGap - minGap);
            gapRemaining = minGap + (span * Math.Clamp(nextUnitRandom(), 0d, 1d));
            inGap = gapRemaining > 0;
            if (inGap) return;
        }

        StartNextTrackInBucket(currentBucketId, currentSiteSeed);
    }

    private void MoveActiveToFadeOut()
    {
        if (active is null) return;
        if (fadingOut is not null)
            RetireSlotImmediately(ref fadingOut);

        fadingOut = active;
        active = null;
        if (catalog.Defaults.FadeSeconds <= 0)
            RetireSlotImmediately(ref fadingOut);
    }

    private void RetireSlotImmediately(ref PlayingSlot? slot)
    {
        if (slot is null) return;
        PlayingSlot retiring = slot;
        slot = null;
        retiring.Voice.Dispose();
        ReleaseClip(retiring.Track.File);
    }

    private void ApplySlotVolume(PlayingSlot slot)
    {
        float next = ComputeVolume(slot.TrackGain, slot.FadeWeight);
        bool extreme = next == 0f || (slot.FadeWeight == 1f && Math.Abs(next - slot.AppliedVolume) > 0f);
        if (extreme || Math.Abs(next - slot.AppliedVolume) >= LevelEpsilon)
        {
            slot.Voice.SetVolume(next);
            slot.AppliedVolume = next;
        }
    }

    private float ComputeVolume(float trackGain, float fadeWeight) =>
        Math.Clamp(trackGain * fadeWeight * catalog.Defaults.MusicVolume * duckGain, 0f, 1f);

    private static float TrackLinearGain(float gainDb) =>
        gainDb == 0f ? 1f : MathF.Pow(10f, gainDb / 20f);

    private IMusicClipHandle? RetainClip(string file)
    {
        if (retainedClips.TryGetValue(file, out RetainedClip? existing))
        {
            existing.RefCount++;
            return existing.Handle;
        }

        IMusicClipHandle? opened = sink.OpenClip(file);
        if (opened is null) return null;
        retainedClips[file] = new RetainedClip(opened) { RefCount = 1 };
        return opened;
    }

    private void ReleaseClip(string file)
    {
        if (!retainedClips.TryGetValue(file, out RetainedClip? entry)) return;
        entry.RefCount--;
        if (entry.RefCount <= 0)
        {
            retainedClips.Remove(file);
            entry.Handle.Dispose();
        }
    }

    private static ulong SeedState(string bucketId, long siteSeed, int cycle)
    {
        ulong h = 14695981039346656037UL;
        foreach (char ch in bucketId)
            h = (h ^ ch) * 1099511628211UL;
        h = (h ^ unchecked((ulong)siteSeed)) * 1099511628211UL;
        h = (h ^ unchecked((ulong)cycle)) * 1099511628211UL;
        h += 0x9e3779b97f4a7c15UL;
        h = (h ^ (h >> 30)) * 0xbf58476d1ce4e5b9UL;
        h = (h ^ (h >> 27)) * 0x94d049bb133111ebUL;
        return h ^ (h >> 31);
    }

    private static double NextSeededUnit(ref ulong state)
    {
        state += 0x9e3779b97f4a7c15UL;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
        z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / (1UL << 53));
    }
}
