using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Read-only runtime parahuman body and clip playback state for one resident (#11668).</summary>
internal readonly record struct PersonPresenceDebugState(
    bool Ready,
    bool Failed,
    bool Playing,
    string? Clip,
    float Speed)
{
    internal string DescribeClip()
    {
        if (Failed) return "failed";
        if (!Ready) return "preparing";
        if (Playing && !string.IsNullOrEmpty(Clip))
            return string.Create(CultureInfo.InvariantCulture, $"{Clip}@{Speed:F1}x");
        if (!string.IsNullOrEmpty(Clip))
            return $"paused({Clip})";
        return "ready(no-clip)";
    }
}

/// <summary>
/// Decoupled runtime <c>rusty-parahuman</c> presentation for the single active stood town (#11641).
/// Consumes <see cref="TownPeopleSim"/>'s live <see cref="ActiveTownPersonSnapshot"/> poses and
/// <see cref="PersonLookSpec"/> (never branching on gameplay roles), builds <see cref="CharacterLod.Low"/>
/// crowd bodies via <see cref="ICharactersService"/> with Wandering Years' 1840s overlay, plays direct
/// lowercase Mixamo-22 clips with zero foot IK and visibility/distance gating, and exposes the
/// <see cref="CharacterLod.Medium"/> + <see cref="CharacterPortraitRequest"/> 3D portrait seam.
/// </summary>
internal sealed class PeoplePresence : IDisposable
{
    internal const string BaseBundlePath = "people/parahuman/base/manifest.json";
    internal const string OverlayBundlePath = "people/parahuman/overlay/manifest.json";
    internal const string ClipsPath = "people/parahuman/townsfolk.clips.glb";

    internal const string ClipIdle = "idle";
    internal const string ClipRelaxedIdle = "relaxed_idle";
    internal const string ClipWork = "work";
    internal const string ClipWalk = "walk";
    internal const string ClipStroll = "stroll";

    private const string HipsJoint = "mixamorig:Hips";
    private const string ClipProducer = "Studio Motion Builder Mixamo";
    private const string ClipLicense = "Local / Mixamo";
    private const uint CrowdSkinTextureSize = 256U;
    private const uint PortraitSkinTextureSize = 256U;
    private const float AnimateDistanceMetres = 75f;
    private const float WalkStrideThreshold = 0.08f;
    private const float ClipFadeSeconds = 0.18f;
    private const float SpeedQuantizeStep = 0.10f;

    private static readonly string[] AllClips = [ClipIdle, ClipRelaxedIdle, ClipWork, ClipWalk, ClipStroll];

    private sealed class ResidentBody(PersonId personId, ulong objectId, CharacterBody body, ulong recipeSeed)
    {
        internal PersonId PersonId { get; } = personId;
        internal ulong ObjectId { get; } = objectId;
        internal CharacterBody Body { get; set; } = body;
        internal ulong RecipeSeed { get; } = recipeSeed;
        internal Appearance? Appearance { get; set; }
        internal AnimationInstance? Instance { get; set; }
        internal bool Ready { get; set; }
        internal bool Failed { get; set; }
        internal bool InSnapshot { get; set; }
        internal string? PlayingClip { get; set; }
        internal float PlayingSpeed { get; set; }
        internal bool Playing { get; set; }
        internal ActiveTownPersonSnapshot LastSnapshot { get; set; }
    }

    private sealed class RetiredResources
    {
        internal ulong ObjectId { get; init; }
        internal AnimationInstance? Instance { get; init; }
        internal Appearance? Appearance { get; init; }
        internal RenderResource? Mesh { get; init; }
    }

    /// <summary>
    /// Tracks live and pending-retirement appearance object IDs within <c>[baseId, baseId + limit)</c> so resident
    /// turnover wrapping past <c>limit</c> never collides with a retained or un-flushed resident's <c>ObjectId</c> (#11641).
    /// </summary>
    internal sealed class AppearanceIdPool
    {
        private readonly ulong baseId;
        private readonly int limit;
        private readonly HashSet<ulong> inUse = [];
        private int nextOffset;

        internal AppearanceIdPool(ulong baseId, int limit)
        {
            if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
            this.baseId = baseId;
            this.limit = limit;
        }

        internal int AllocatedCount => inUse.Count;

        internal bool TryRent(out ulong objectId)
        {
            if (inUse.Count >= limit)
            {
                objectId = 0;
                return false;
            }

            for (int probe = 0; probe < limit; probe++)
            {
                int slot = (nextOffset + probe) % limit;
                ulong candidate = baseId + (ulong)slot;
                if (inUse.Add(candidate))
                {
                    nextOffset = (slot + 1) % limit;
                    objectId = candidate;
                    return true;
                }
            }

            objectId = 0;
            return false;
        }

        internal void Release(ulong objectId) => inUse.Remove(objectId);

        internal void Clear()
        {
            inUse.Clear();
            nextOffset = 0;
        }
    }

    private readonly IEngineContext engine;
    private readonly Func<Vector3, Vector3> toLocal;
    private readonly ParahumanArchetypeCatalog? archetypes;
    private readonly bool deferredBodies;
    private readonly bool includeGarments;
    private readonly AppearanceIdPool idPool;
    private readonly Dictionary<PersonId, ResidentBody> residents = [];
    private readonly List<RetiredResources> retired = [];
    private readonly HashSet<PersonId> seenThisFrame = [];

    private CharacterBundleHandle? bundle;
    private RenderResource? clipPack;
    private bool resourcesInitialized;
    private bool overlayLoaded;
    private string? initError;
    private string? activeTownKey;
    private Vector3 lastPlayerWorldPos;
    private bool disposed;

    internal PeoplePresence(
        IEngineContext engine,
        Func<Vector3, Vector3> toLocal,
        ParahumanArchetypeCatalog? archetypes = null,
        bool deferredBodies = true,
        bool includeGarments = true,
        int slotLimit = ProductIds.PeopleAppearanceLimit)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.toLocal = toLocal ?? throw new ArgumentNullException(nameof(toLocal));
        this.archetypes = archetypes;
        this.deferredBodies = deferredBodies;
        this.includeGarments = includeGarments;
        if (slotLimit <= 0 || slotLimit > ProductIds.PeopleAppearanceLimit)
            throw new ArgumentOutOfRangeException(nameof(slotLimit));
        idPool = new(ProductIds.PeopleAppearanceBase, slotLimit);
    }

    internal bool ResourcesReady => bundle is not null && clipPack is not null;
    internal bool OverlayLoaded => overlayLoaded;
    internal string? InitError => initError;
    internal int ActiveBodyCount => residents.Count;
    internal int ReadyBodyCount => residents.Values.Count(r => r.Ready);
    internal int PreparingBodyCount => residents.Values.Count(r => !r.Ready && !r.Failed);
    internal int AnimatingCount => residents.Values.Count(r => r.Playing);
    internal int FailedBodyCount => residents.Values.Count(r => r.Failed);

    /// <summary>Looks up one resident's live runtime parahuman body and clip playback state for debug inspection (#11668).</summary>
    internal bool TryGetDebugState(PersonId personId, out PersonPresenceDebugState state)
    {
        if (!disposed && residents.TryGetValue(personId, out ResidentBody? entry))
        {
            state = new PersonPresenceDebugState(entry.Ready, entry.Failed, entry.Playing, entry.PlayingClip, entry.PlayingSpeed);
            return true;
        }

        state = default;
        return false;
    }

    /// <summary>
    /// Synchronizes live parahuman bodies with <see cref="TownPeopleSim"/>'s visible snapshots for one frame.
    /// Does not touch Engine snapshots directly; call <see cref="Facts"/> before <c>PublishSnapshot</c> and
    /// <see cref="AfterAppearanceSnapshot"/> immediately after.
    /// </summary>
    internal void Sync(string? townKey, IReadOnlyList<ActiveTownPersonSnapshot> visible, Vector3 playerWorldPos)
    {
        if (disposed) return;
        lastPlayerWorldPos = playerWorldPos;

        if (townKey is null || visible.Count == 0)
        {
            if (residents.Count > 0 || activeTownKey is not null)
                RetireAll();
            activeTownKey = townKey;
            return;
        }

        if (!string.Equals(activeTownKey, townKey, StringComparison.Ordinal))
        {
            RetireAll();
            activeTownKey = townKey;
        }

        if (!EnsureResourcesLoaded())
            return;

        seenThisFrame.Clear();
        foreach (ActiveTownPersonSnapshot snap in visible)
        {
            seenThisFrame.Add(snap.Person.Id);
            if (!residents.TryGetValue(snap.Person.Id, out ResidentBody? entry))
            {
                if (!idPool.TryRent(out ulong objectId)) continue;
                try
                {
                    entry = CreateResidentBody(snap, objectId);
                    residents[snap.Person.Id] = entry;
                }
                catch
                {
                    idPool.Release(objectId);
                    throw;
                }
            }

            entry.LastSnapshot = snap;
            if (!entry.Ready && !entry.Failed)
                PollReady(entry);
        }

        // Retire residents who stepped IndoorsOffStage or became Suppressed.
        List<PersonId>? gone = null;
        foreach (PersonId id in residents.Keys)
        {
            if (!seenThisFrame.Contains(id))
                (gone ??= []).Add(id);
        }

        if (gone is not null)
        {
            foreach (PersonId id in gone)
            {
                RetireEntry(residents[id]);
                residents.Remove(id);
            }
        }
    }

    /// <summary>Emits <see cref="AppearanceFact"/> records for every ready visible resident in the active town.</summary>
    internal AppearanceFact[] Facts(bool visible)
    {
        if (disposed || !visible || residents.Count == 0)
        {
            foreach (ResidentBody entry in residents.Values)
                entry.InSnapshot = false;
            return [];
        }

        List<AppearanceFact> facts = new(residents.Count);
        foreach (ResidentBody entry in residents.Values)
        {
            if (!entry.Ready || entry.Appearance is not Appearance appearance)
            {
                entry.InSnapshot = false;
                continue;
            }

            Vector3 localPos = toLocal(entry.LastSnapshot.WorldPos);
            Quaternion rot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, entry.LastSnapshot.YawRadians);
            facts.Add(new AppearanceFact(entry.ObjectId, false, 0, new Transform(localPos, rot, Vector3.One), appearance, true, RenderLayer.Scene));
            entry.InSnapshot = true;
        }

        return [.. facts];
    }

    /// <summary>
    /// Creates animation instances for newly published bodies, drives direct lowercase clip playback gated by
    /// visibility and player distance (zero foot IK), and disposes retired resources safely after the snapshot.
    /// </summary>
    internal void AfterAppearanceSnapshot(bool drawn)
    {
        if (disposed) return;

        // 1. Safely dispose retired instances/appearances/meshes now that the published snapshot no longer references them.
        FlushRetired();

        if (!ResourcesReady) return;

        // 2. Drive direct clip playback ONLY for bodies currently drawn and within AnimateDistanceMetres.
        foreach (ResidentBody entry in residents.Values)
        {
            if (!entry.Ready || entry.Appearance is not Appearance appearance) continue;

            if (!drawn || !entry.InSnapshot)
            {
                PauseEntry(entry);
                continue;
            }

            float distSq = Vector3.DistanceSquared(entry.LastSnapshot.WorldPos, lastPlayerWorldPos);
            if (distSq > AnimateDistanceMetres * AnimateDistanceMetres)
            {
                PauseEntry(entry);
                continue;
            }

            entry.Instance ??= engine.Animation.CreateInstance(new AnimationInstanceRequest(appearance, entry.ObjectId));

            (string desiredClip, float desiredSpeed) = SelectClip(entry.LastSnapshot);
            float quantizedSpeed = MathF.Round(desiredSpeed / SpeedQuantizeStep) * SpeedQuantizeStep;
            bool changed = !entry.Playing
                || !string.Equals(entry.PlayingClip, desiredClip, StringComparison.Ordinal)
                || MathF.Abs(entry.PlayingSpeed - quantizedSpeed) >= SpeedQuantizeStep;

            if (changed)
            {
                float phase = entry.Playing ? 0f : (float)TownPopulation.Unit($"clip-phase|{entry.PersonId.Value}");
                float fade = entry.Playing ? ClipFadeSeconds : 0f;
                engine.Animation.SetPlayback(new AnimationPlaybackRequest(
                    entry.Instance,
                    AnimationPlaybackKind.Play,
                    desiredClip,
                    AnimationLoopMode.Repeat,
                    quantizedSpeed,
                    1f,
                    true,
                    fade,
                    false,
                    phase));
                entry.Playing = true;
                entry.PlayingClip = desiredClip;
                entry.PlayingSpeed = quantizedSpeed;
            }
        }
    }

    /// <summary>
    /// Reserved 3D portrait seam (#11641, settled by Patch 2026-12-12): builds a <see cref="CharacterLod.Medium"/>
    /// body with the 8 facial expression morph targets and eyeballs ready for <see cref="ApplyPortrait"/>.
    /// Caller owns the returned <see cref="CharacterBody.Mesh"/> resource.
    /// </summary>
    internal CharacterBody? CreatePortraitBody(PersonRecord person, bool withGarments = true)
    {
        ArgumentNullException.ThrowIfNull(person);
        if (disposed || !EnsureResourcesLoaded() || bundle is not CharacterBundleHandle b || clipPack is not RenderResource pack)
            return null;

        byte[] recipe = PersonRecipeBuilder.BuildUtf8(person, archetypes, withGarments);
        CharacterBody body = engine.Characters.CreateBody(
            new CharacterBodyRequest(b, recipe, CharacterLod.Medium, pack, PortraitSkinTextureSize, Nearest: true, Deferred: false, SoftSlots: ""));
        engine.Animation.AssociateAnimationClipPackByJointNames(new(body.Mesh, pack, ClipProducer, ClipLicense));
        return body;
    }

    /// <summary>
    /// Drives blinking, eye dart, eye gaze, mood, and speech-level mouth morphs on a <see cref="CharacterLod.Medium"/>
    /// portrait instance on unscaled host time (continues moving while gameplay time is held in dialogue).
    /// </summary>
    internal void ApplyPortrait(
        AnimationInstance instance,
        CharacterMood mood,
        float speechLevel,
        CharacterExpression extraExpression = default,
        bool autoBlink = true,
        float gazeYawDegrees = 0f,
        float gazePitchDegrees = 0f)
    {
        ArgumentNullException.ThrowIfNull(instance);
        engine.Characters.SetPortrait(new CharacterPortraitRequest(
            instance, mood, extraExpression, Math.Clamp(speechLevel, 0f, 1f), autoBlink));
        engine.Characters.SetGaze(new CharacterGazeRequest(instance, gazeYawDegrees, gazePitchDegrees));
    }

    /// <summary>Retires every active town body (caller must still publish an empty snapshot before disposal).</summary>
    internal void ReleaseTown()
    {
        RetireAll();
        activeTownKey = null;
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"town={activeTownKey ?? "none"} ready={ReadyBodyCount}/{ActiveBodyCount} preparing={PreparingBodyCount} " +
        $"animating={AnimatingCount} failed={FailedBodyCount} overlay={overlayLoaded} bundle={(ResourcesReady ? "open" : initError ?? "unopened")}");

    public void Dispose()
    {
        if (disposed) return;
        RetireAll();
        FlushRetired();
        idPool.Clear();
        if (bundle is CharacterBundleHandle b)
        {
            engine.Characters.CloseBundle(b);
            bundle = null;
        }

        if (clipPack is RenderResource pack)
        {
            pack.Dispose();
            clipPack = null;
        }

        disposed = true;
    }

    private bool EnsureResourcesLoaded()
    {
        if (resourcesInitialized) return ResourcesReady;
        resourcesInitialized = true;
        try
        {
            using ContentReference clipsRef = engine.Content.OpenReference(new(ClipsPath));
            clipPack = engine.Animation.OpenAnimationClipPackFromContent(new(clipsRef));

            CharacterBundleHandle opened = engine.Characters.OpenBundle(new CharacterBundleRequest(BaseBundlePath));
            try
            {
                engine.Characters.ExtendBundle(new CharacterBundleOverlayRequest(opened, OverlayBundlePath));
                overlayLoaded = true;
            }
            catch (EngineCallException)
            {
                // Overlay is optional when running against a bare base bundle; continue cleanly.
                overlayLoaded = false;
            }

            bundle = opened;
            initError = null;
            return true;
        }
        catch (Exception ex) when (ex is EngineCallException or InvalidOperationException)
        {
            initError = ex.Message;
            if (clipPack is RenderResource p)
            {
                p.Dispose();
                clipPack = null;
            }

            return false;
        }
    }

    private ResidentBody CreateResidentBody(ActiveTownPersonSnapshot snap, ulong objectId)
    {
        byte[] recipe = PersonRecipeBuilder.BuildUtf8(snap.Person, archetypes, includeGarments);
        CharacterBodyRequest request = new(
            bundle!.Value, recipe, CharacterLod.Low, clipPack!, CrowdSkinTextureSize, Nearest: true, Deferred: deferredBodies, SoftSlots: "");
        CharacterBody body = engine.Characters.CreateBody(request);
        ResidentBody entry = new(snap.Person.Id, objectId, body, snap.Person.RecipeSeed) { LastSnapshot = snap };
        if (body.Ready)
            FinalizeReadyBody(entry, body);
        return entry;
    }

    private void PollReady(ResidentBody entry)
    {
        try
        {
            CharacterBody polled = engine.Characters.ReadBody(entry.Body.Mesh);
            if (!polled.Ready) return;
            entry.Body = polled;
            FinalizeReadyBody(entry, polled);
        }
        catch (EngineCallException)
        {
            entry.Failed = true;
        }
    }

    private void FinalizeReadyBody(ResidentBody entry, CharacterBody built)
    {
        engine.Animation.AssociateAnimationClipPackByJointNames(new(built.Mesh, clipPack!, ClipProducer, ClipLicense));
        Vector3 hipsScale = new(built.HipsScale, built.HipsScale, built.HipsScale);
        foreach (string clip in AllClips)
            engine.Animation.FitAnimationClipTranslation(new(built.Mesh, clipPack!, clip, HipsJoint, hipsScale, Vector3.Zero));
        entry.Appearance = engine.Animation.CreateAnimatedMeshAppearance(new(built.Mesh));
        entry.Ready = true;
    }

    private void PauseEntry(ResidentBody entry)
    {
        if (!entry.Playing || entry.Instance is null) return;
        engine.Animation.SetPlayback(new AnimationPlaybackRequest(
            entry.Instance, AnimationPlaybackKind.Stop, "", AnimationLoopMode.Once, 1f, 0f, false, 0f, false, 0f));
        entry.Playing = false;
        entry.PlayingClip = null;
    }

    private void RetireAll()
    {
        foreach (ResidentBody entry in residents.Values)
            RetireEntry(entry);
        residents.Clear();
    }

    private void RetireEntry(ResidentBody entry)
    {
        retired.Add(new RetiredResources
        {
            ObjectId = entry.ObjectId,
            Instance = entry.Instance,
            Appearance = entry.Appearance,
            Mesh = entry.Body.Mesh,
        });
        entry.Instance = null;
        entry.Appearance = null;
        entry.InSnapshot = false;
        entry.Playing = false;
    }

    private void FlushRetired()
    {
        if (retired.Count == 0) return;
        foreach (RetiredResources item in retired)
        {
            item.Instance?.Dispose();
            item.Appearance?.Dispose();
            item.Mesh?.Dispose();
            idPool.Release(item.ObjectId);
        }

        retired.Clear();
    }

    /// <summary>Selects a lowercase clip ID and speed purely from live locomotion/activity state (zero role branching).</summary>
    internal static (string ClipId, float Speed) SelectClip(ActiveTownPersonSnapshot snap)
    {
        if (snap.State == TownPersonState.Walking && snap.Stride >= WalkStrideThreshold)
        {
            string walkClip = snap.Activity == "stroll" ? ClipStroll : ClipWalk;
            float speed = Math.Clamp(0.65f + (snap.Stride * 0.55f), 0.65f, 1.30f);
            return (walkClip, speed);
        }

        double pick = TownPopulation.Unit($"idle-clip|{snap.Person.Id.Value}|{snap.Activity}");
        float rate = 0.90f + ((float)TownPopulation.Unit($"idle-rate|{snap.Person.Id.Value}") * 0.20f);
        if (snap.Activity == "work")
        {
            string workClip = pick < 0.45 ? ClipWork : pick < 0.75 ? ClipRelaxedIdle : ClipIdle;
            return (workClip, rate);
        }

        string idleClip = pick < 0.5 ? ClipIdle : ClipRelaxedIdle;
        return (idleClip, rate);
    }
}
