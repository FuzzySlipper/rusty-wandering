using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Footwork;
using RustyWorlds.Presentation;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Read-only runtime body, MotionBank, MotionSequence, HeldProp, HumanoidRagdoll, Footwork, and clip playback state for one resident (#11668, #11720, #13421, #13441).</summary>
internal readonly record struct PersonPresenceDebugState(
    bool Ready,
    bool Failed,
    bool Playing,
    string? Clip,
    float Speed,
    string? ActiveLayer = null,
    bool LookAtActive = false,
    bool MotionBankBacked = false,
    bool PlantedFeet = false,
    int TwistCount = 0,
    int FootfallCount = 0,
    string? LastSurface = null,
    bool SequenceInterrupted = false,
    bool RagdollActive = false,
    bool RagdollResting = false,
    bool PropDropped = false,
    string? PropStance = null)
{
    internal string DescribeClip()
    {
        if (Failed) return "failed";
        if (!Ready) return "preparing";
        string baseDesc = Playing && !string.IsNullOrEmpty(Clip)
            ? string.Create(CultureInfo.InvariantCulture, $"{Clip}@{Speed:F1}x")
            : !string.IsNullOrEmpty(Clip)
                ? $"paused({Clip})"
                : "ready(no-clip)";
        if (!string.IsNullOrEmpty(ActiveLayer))
            baseDesc += $"+{ActiveLayer}";
        if (SequenceInterrupted)
            baseDesc += "+seq";
        if (RagdollActive)
            baseDesc += RagdollResting ? "+ragdoll(rest)" : "+ragdoll";
        if (PropDropped)
            baseDesc += "+prop(dropped)";
        else if (!string.IsNullOrEmpty(PropStance))
            baseDesc += $"+prop({PropStance})";
        if (LookAtActive)
            baseDesc += "+look";
        if (MotionBankBacked)
            baseDesc += "+bank";
        if (PlantedFeet)
            baseDesc += "+planted";
        if (TwistCount > 0)
            baseDesc += string.Create(CultureInfo.InvariantCulture, $"+twists({TwistCount})");
        if (FootfallCount > 0)
            baseDesc += string.Create(CultureInfo.InvariantCulture, $"+steps({FootfallCount}:{(LastSurface ?? "ground")})");
        return baseDesc;
    }
}

/// <summary>
/// Decoupled runtime civilian presentation for the single active stood town (#11641, #11720, #13421).
/// Consumes <see cref="TownPeopleSim"/>'s live <see cref="ActiveTownPersonSnapshot"/> poses and
/// <see cref="PersonLookSpec"/> (never branching on gameplay roles), drives <see cref="MotionBank"/> +
/// <see cref="PlantedLegs"/> + <see cref="Steps"/> + <see cref="Footsteps"/> + <see cref="Ue5HumanoidRig"/> twists
/// on fitted residents (<see cref="FittedResidents"/>), and drives a 3-tier animation + <see cref="PlantedLegs"/> /
/// <see cref="Footsteps"/> stack on fallback <c>rusty-parahuman</c> crowds from <see cref="PeopleAnimationsConfig"/>
/// (<c>content/game/people/animations.json</c>).
/// </summary>
internal sealed class PeoplePresence : IDisposable
{
    internal const string BaseBundlePath = "people/parahuman/base/manifest.json";
    internal const string OverlayBundlePath = "people/parahuman/overlay/manifest.json";
    internal const string ClipsPath = "people/parahuman/townsfolk.clips.glb";

    internal const string ClipIdle = "idle";
    internal const string ClipRelaxedIdle = "relaxed_idle";
    internal const string ClipWork = "work";
    internal const string ClipCrossedArms = "crossed_arms";
    internal const string ClipWalk = "walk";
    internal const string ClipStroll = "stroll";
    internal const string ClipHurry = "hurry";

    /// <summary>Struck down (#12612). Whoever gets up does so by the same way back.</summary>
    internal const string ClipFall = "fall";

    private const string HipsJoint = "mixamorig:Hips";
    private const string NeckJointName = "mixamorig:Neck";
    private const string HeadJointName = "mixamorig:Head";
    private static readonly LegNames MixamoLeftLeg = new("mixamorig:LeftUpLeg", "mixamorig:LeftLeg", "mixamorig:LeftFoot", "mixamorig:LeftToeBase");
    private static readonly LegNames MixamoRightLeg = new("mixamorig:RightUpLeg", "mixamorig:RightLeg", "mixamorig:RightFoot", "mixamorig:RightToeBase");
    private const string AmbientBreatheLayerId = "additive-idle-breathe";
    private const string FlinchLayerId = "additive-flinch";
    private const string ClipProducer = "Studio Motion Builder Mixamo";
    private const string ClipLicense = "Local / Mixamo";
    private const uint CrowdSkinTextureSize = 256U;
    private const uint PortraitSkinTextureSize = 256U;
    private const float WalkStrideThreshold = 0.08f;
    private const float FallFadeSeconds = 0.12f;

    /// <summary>The stride at which the running clip's feet keep to the ground: 4.5 m/s, against a walk's 1.45.</summary>
    private const float RunningClipStride = 3.1f;
    private const float SpeedQuantizeStep = 0.10f;
    private const float LookAtEngageFovDegrees = 75f;
    private const float LookAtSmoothRate = 5.5f;
    private const float LookAtActiveEpsilon = 0.01f;

    private sealed class ResolvedLayer(
        string id,
        uint clipIndex,
        bool additive,
        float weight,
        float referenceTime,
        AnimationJointWeight[] jointWeights)
    {
        internal string Id { get; } = id;
        internal uint ClipIndex { get; } = clipIndex;
        internal bool Additive { get; } = additive;
        internal float Weight { get; } = weight;
        internal float ReferenceTime { get; } = referenceTime;
        internal AnimationJointWeight[] JointWeights { get; } = jointWeights;
    }

    private sealed class ResidentBody(PersonId personId, ulong objectId, CharacterBody body, ulong recipeSeed, ClothingWeatherTier weatherTier, byte[] recipe)
    {
        internal PersonId PersonId { get; } = personId;
        internal ulong ObjectId { get; } = objectId;
        internal CharacterBody Body { get; set; } = body;
        internal ulong RecipeSeed { get; } = recipeSeed;
        internal ClothingWeatherTier WeatherTier { get; set; } = weatherTier;
        internal byte[] Recipe { get; } = recipe;
        internal Appearance? Appearance { get; set; }
        internal AnimationInstance? Instance { get; set; }
        internal bool Ready { get; set; }
        internal bool Failed { get; set; }
        internal bool InSnapshot { get; set; }
        internal string? PlayingClip { get; set; }
        internal float PlayingSpeed { get; set; }
        internal bool Playing { get; set; }

        /// <summary>How far down they are held, or that the fall plays by itself to its end.</summary>
        internal float ShownFallen { get; set; }
        internal bool FallsByItself { get; set; }
        internal int IdleVariantEpoch { get; set; }
        internal double NextIdleVariationAt { get; set; }
        internal string? LastActivity { get; set; }
        internal uint? NeckJoint { get; set; }
        internal uint? HeadJoint { get; set; }
        internal Dictionary<string, ResolvedLayer>? Layers { get; set; }
        internal string? ActiveLayerId { get; set; }
        internal string? RequestedLayerId { get; set; }
        internal float RequestedLayerWeight { get; set; } = 1f;
        internal float RequestedLayerTime { get; set; }
        internal float LookAtWeight { get; set; }
        internal float LookAtYawRad { get; set; }
        internal float LookAtPitchRad { get; set; }
        internal bool LookAtApplied { get; set; }
        internal bool PoseApplied { get; set; }
        internal ActiveTownPersonSnapshot LastSnapshot { get; set; }
        internal PersonHeldPropBinding? HeldProp { get; set; }
        internal ulong? HeldPropObjectId { get; set; }
        internal bool PropHung { get; set; }
        internal PlantedLegs? Legs { get; set; }
        internal HipsInClip? StandHips { get; set; }
        internal HipsInClip? WalkHips { get; set; }
        internal CivilianFootworkState? Footwork { get; set; }
        internal JointTwist[] Twists { get; set; } = [];
        internal OfFeet<Vector3> CurrentHips { get; set; }
        internal Transform GroundedTransform { get; set; } = new(Vector3.Zero, Quaternion.Identity, Vector3.One);
        internal bool WasFallen { get; set; }
    }

    private sealed class RetiredResources
    {
        internal ulong ObjectId { get; init; }
        internal AnimationInstance? Instance { get; init; }
        internal Appearance? Appearance { get; init; }
        internal RenderResource? Mesh { get; init; }
        internal byte[]? Recipe { get; init; }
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
    internal FittedWardrobe Wardrobe { get; }
    internal FittedResidents Fittings { get; }
    internal CivilianRagdollWorld Ragdolls { get; }
    internal FittedLook? FittedFor(PersonId id) => Fittings.Assigned.GetValueOrDefault(id);
    private readonly Func<Vector3, Vector3> toLocal;
    private readonly Func<Vector3, FootstepKind, SurfaceTag>? surfaceAt;
    private readonly Action<PersonId, Footfall>? onFootfall;
    private readonly PersonHeldProps heldProps;
    private readonly ParahumanArchetypeCatalog? archetypes;
    private readonly PeopleAnimationsConfig animations;
    private readonly bool deferredBodies;
    private readonly bool includeGarments;
    private readonly AppearanceIdPool idPool;
    private readonly Dictionary<PersonId, ResidentBody> residents = [];
    private readonly Dictionary<PersonId, CivilianMotionTestOverride> motionOverrides = [];
    private readonly List<RetiredResources> retired = [];
    private readonly HashSet<PersonId> seenThisFrame = [];
    private readonly TwoBoneIk[] legIkScratch = new TwoBoneIk[PlantedLegs.Chains];
    private readonly JointOverride[] poseOverrideScratch = new JointOverride[PlantedLegs.Turns + 2];
    private readonly AnimationClipLayer[] layerScratch = new AnimationClipLayer[1];
    private readonly Footfall[] footfallScratch = new Footfall[4];

    private CivilianMotionTestOverride? globalMotionOverride;
    private CharacterBundleHandle? bundle;
    private RenderResource? clipPack;
    private bool resourcesInitialized;
    private bool overlayLoaded;
    private string? initError;
    private string? activeTownKey;
    private Vector3 lastPlayerWorldPos;
    private ClothingWeatherTier currentWeatherTier = ClothingWeatherTier.Fair;
    private double animClockSeconds;
    private float pendingDeltaSeconds;
    private bool disposed;

    internal PeoplePresence(
        IEngineContext engine,
        Func<Vector3, Vector3> toLocal,
        ParahumanArchetypeCatalog? archetypes = null,
        PeopleAnimationsConfig? animations = null,
        bool deferredBodies = true,
        bool includeGarments = true,
        int slotLimit = ProductIds.PeopleAppearanceLimit,
        Func<Vector3, FootstepKind, SurfaceTag>? surfaceAt = null,
        Action<PersonId, Footfall>? onFootfall = null,
        Func<SpatialSession?>? session = null,
        PeopleCatalog? peopleCatalog = null)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.toLocal = toLocal ?? throw new ArgumentNullException(nameof(toLocal));
        this.surfaceAt = surfaceAt;
        this.onFootfall = onFootfall;
        heldProps = new PersonHeldProps(this.engine);
        Ragdolls = new CivilianRagdollWorld(this.engine, session);
        Wardrobe = new FittedWardrobe(this.engine);
        Fittings = new FittedResidents(Wardrobe, toLocal, this.engine, heldProps, surfaceAt, onFootfall, Ragdolls, peopleCatalog);
        this.archetypes = archetypes;
        this.animations = animations ?? PeopleAnimationsConfig.Default;
        this.deferredBodies = deferredBodies;
        this.includeGarments = includeGarments;
        if (slotLimit <= 0 || slotLimit > ProductIds.PeopleAppearanceLimit)
            throw new ArgumentOutOfRangeException(nameof(slotLimit));
        idPool = new(ProductIds.PeopleAppearanceBase, slotLimit);
    }

    internal bool ResourcesReady => bundle is not null && clipPack is not null;
    internal bool OverlayLoaded => overlayLoaded;
    internal string? InitError => initError;
    internal int ActiveBodyCount => residents.Count + Fittings.Count;
    internal int ReadyBodyCount => residents.Values.Count(r => r.Ready) + Fittings.Count;
    internal int PreparingBodyCount => residents.Values.Count(r => !r.Ready && !r.Failed);
    internal int AnimatingCount => residents.Values.Count(r => r.Playing) + Fittings.Count;
    internal int LayeredCount => residents.Values.Count(r => r.ActiveLayerId is not null) + Fittings.LayeredCount;
    internal int LookAtCount => residents.Values.Count(r => r.LookAtApplied) + Fittings.LookAtCount;
    internal int PlantedCount => residents.Values.Count(r => r.Footwork is { IsPlanted: true }) + Fittings.PlantedCount;
    internal int TotalFootfalls => residents.Values.Sum(r => r.Footwork?.TotalFootfalls ?? 0) + Fittings.TotalFootfalls;
    internal int FailedBodyCount => residents.Values.Count(r => r.Failed);
    internal ClothingWeatherTier CurrentWeatherTier => currentWeatherTier;
    internal ClothingWeatherTier? FallbackWeatherTierFor(PersonId personId) =>
        residents.TryGetValue(personId, out ResidentBody? entry) ? entry.WeatherTier : null;

    /// <summary>Looks up one resident's live runtime body and clip playback state for debug inspection (#11668, #11720, #13421).</summary>
    internal bool TryGetDebugState(PersonId personId, out PersonPresenceDebugState state)
    {
        if (!disposed && Fittings.TryRead(personId, out state)) return true;
        if (!disposed && residents.TryGetValue(personId, out ResidentBody? entry))
        {
            state = new PersonPresenceDebugState(
                entry.Ready,
                entry.Failed,
                entry.Playing,
                entry.PlayingClip,
                entry.PlayingSpeed,
                entry.ActiveLayerId,
                entry.LookAtApplied,
                MotionBankBacked: false,
                PlantedFeet: entry.Footwork?.IsPlanted ?? false,
                TwistCount: entry.Twists.Length,
                FootfallCount: entry.Footwork?.TotalFootfalls ?? 0,
                LastSurface: entry.Footwork?.LastFootfall?.Surface.Name);
            return true;
        }

        state = default;
        return false;
    }

    /// <summary>
    /// Requests a named masked override or additive layer from <c>animations.json</c> onto one ready resident (#11720),
    /// applied on the next <see cref="AfterAppearanceSnapshot"/> call (pass <c>null</c> to clear).
    /// </summary>
    internal bool TrySetLayer(PersonId personId, string? layerId, float timeSeconds = 0f, float weightScale = 1f)
    {
        if (disposed) return false;
        if (Fittings.FigureFor(personId) is not null)
        {
            if (string.IsNullOrEmpty(layerId))
                motionOverrides.Remove(personId);
            else
                motionOverrides[personId] = new CivilianMotionTestOverride(LayerId: layerId, LayerWeight: Math.Clamp(weightScale, 0f, 1f));
            return true;
        }

        if (!residents.TryGetValue(personId, out ResidentBody? entry))
            return false;

        if (string.IsNullOrEmpty(layerId))
        {
            entry.RequestedLayerId = null;
            return true;
        }

        if (!animations.Layers.ContainsKey(layerId))
            return false;

        entry.RequestedLayerId = layerId;
        entry.RequestedLayerTime = MathF.Max(0f, timeSeconds);
        entry.RequestedLayerWeight = Math.Clamp(weightScale, 0f, 1f);
        return true;
    }

    /// <summary>Sets or clears a live/headless civilian animation test override for one resident or all residents (#13421).</summary>
    internal void SetMotionTestOverride(PersonId? target, CivilianMotionTestOverride? motionOverride)
    {
        if (target is PersonId id)
        {
            if (motionOverride is null) motionOverrides.Remove(id);
            else motionOverrides[id] = motionOverride;
        }
        else
        {
            globalMotionOverride = motionOverride;
            if (motionOverride is null) motionOverrides.Clear();
        }
    }

    internal CivilianMotionTestOverride? GetMotionTestOverride(PersonId personId) =>
        motionOverrides.TryGetValue(personId, out CivilianMotionTestOverride? specific)
            ? specific
            : globalMotionOverride;

    /// <summary>Notifies fitted resident presentation of a real connecting blow from <c>TownBlows</c> (#13441).</summary>
    internal void NotifyBlow(PersonId personId, Vector3 impactDirection, bool wentDown)
    {
        if (disposed) return;
        Fittings.NotifyHit(personId, impactDirection, wentDown);
    }

    /// <summary>Shifts foot tracking cleanly across a world-origin rebase without phantom footsteps (#13421).</summary>
    internal void MoveOrigin(Vector3 delta)
    {
        if (disposed) return;
        Fittings.MoveOrigin(delta);
        foreach (ResidentBody entry in residents.Values)
            entry.Footwork?.MoveOrigin(delta);
    }

    /// <summary>Rebases any active humanoid ragdoll <see cref="DynamicsWorld"/> cleanly on world-origin commit (#13441).</summary>
    internal void OnOriginCommitted(WorldOriginCommitReceipt receipt)
    {
        if (disposed) return;
        Ragdolls.OnOriginCommitted(receipt);
    }

    /// <summary>
    /// Synchronizes live civilian bodies with <see cref="TownPeopleSim"/>'s visible snapshots for one frame.
    /// Does not touch Engine snapshots directly; call <see cref="Facts"/> before <c>PublishSnapshot</c> and
    /// <see cref="AfterAppearanceSnapshot"/> immediately after.
    /// </summary>
    internal void Sync(
        string? townKey,
        IReadOnlyList<ActiveTownPersonSnapshot> visible,
        Vector3 playerWorldPos,
        EnvironmentChannels weather = default,
        Func<Vector3, EnvironmentChannels>? weatherAt = null)
    {
        if (disposed) return;
        lastPlayerWorldPos = playerWorldPos;
        currentWeatherTier = PeopleWeatherClothing.Resolve(weather, currentWeatherTier);

        if (townKey is null || visible.Count == 0)
        {
            if (residents.Count > 0 || Fittings.Count > 0 || activeTownKey is not null)
                RetireAll();
            activeTownKey = townKey;
            pendingDeltaSeconds = 0f;
            return;
        }

        // Whoever comes into town along with the player keeps their body (#12613); those left behind lose theirs below.
        activeTownKey = townKey;
        Vector3 playerLocalPos = toLocal(playerWorldPos);
        float stepDt = pendingDeltaSeconds;
        pendingDeltaSeconds = 0f;

        Fittings.Begin();
        seenThisFrame.Clear();
        foreach (ActiveTownPersonSnapshot snap in visible)
        {
            CivilianMotionTestOverride? testOverride = GetMotionTestOverride(snap.Person.Id);
            if (Fittings.TryPlace(snap, playerLocalPos, testOverride)) continue;
            if (!EnsureResourcesLoaded()) continue;
            seenThisFrame.Add(snap.Person.Id);
            EnvironmentChannels spotWeather = weatherAt is not null ? weatherAt(snap.WorldPos) : weather;
            if (!residents.TryGetValue(snap.Person.Id, out ResidentBody? entry))
            {
                ClothingWeatherTier initialTier = PeopleWeatherClothing.Resolve(spotWeather, ClothingWeatherTier.Fair);
                byte[] initialRecipe = PersonRecipeBuilder.BuildUtf8(snap.Person, archetypes, includeGarments, initialTier, Fittings.DrawnFor(snap.Person.Id));
                if (HasPendingRetiredRecipe(initialRecipe) || !idPool.TryRent(out ulong objectId)) continue;
                try
                {
                    entry = CreateResidentBody(snap, objectId, initialTier, initialRecipe);
                    residents[snap.Person.Id] = entry;
                }
                catch
                {
                    idPool.Release(objectId);
                    throw;
                }
            }
            else
            {
                ClothingWeatherTier nextTier = PeopleWeatherClothing.Resolve(spotWeather, entry.WeatherTier);
                if (nextTier != entry.WeatherTier)
                {
                    byte[] nextRecipe = PersonRecipeBuilder.BuildUtf8(snap.Person, archetypes, includeGarments, nextTier, Fittings.DrawnFor(snap.Person.Id));
                    if (nextRecipe.AsSpan().SequenceEqual(entry.Recipe))
                    {
                        entry.WeatherTier = nextTier;
                    }
                    else if (!HasPendingRetiredRecipe(nextRecipe) && idPool.TryRent(out ulong newObjectId))
                    {
                        try
                        {
                            ResidentBody replacement = CreateResidentBody(snap, newObjectId, nextTier, nextRecipe);
                            RetireEntry(entry);
                            residents[snap.Person.Id] = replacement;
                            entry = replacement;
                        }
                        catch
                        {
                            idPool.Release(newObjectId);
                            throw;
                        }
                    }
                }
            }

            entry.LastSnapshot = snap;
            if (!entry.Ready && !entry.Failed)
                PollReady(entry);
            if (entry.Ready)
                UpdateParahumanGroundPlacement(entry, stepDt);
        }

        Fittings.End();

        // Retire residents who stepped IndoorsOffStage.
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

    /// <summary>
    /// Hangs each newly ready or re-entered resident's held tool/weapon/lantern onto its hand joint via
    /// <see cref="MeshJointAttachment"/> right before <c>PublishSnapshot</c> (matching <c>WildlifeMeshBodies</c> #10956).
    /// </summary>
    internal void BeforeAppearanceSnapshot(bool drawn)
    {
        if (disposed) return;
        Fittings.BeforeAppearanceSnapshot(drawn);
        if (!drawn)
        {
            foreach (ResidentBody entry in residents.Values)
                entry.PropHung = false;
            return;
        }

        foreach (ResidentBody entry in residents.Values)
        {
            if (entry.PropHung || !entry.Ready || entry.Appearance is not Appearance bodyLook)
                continue;
            if (entry.HeldProp is not PersonHeldPropBinding prop || entry.HeldPropObjectId is not ulong propId)
                continue;
            if (heldProps.TryGetAppearance(prop.ContentPath) is not Appearance propLook)
                continue;

            Transform bodyTransform = entry.Footwork is { Initialized: true }
                ? entry.GroundedTransform
                : new Transform(toLocal(entry.LastSnapshot.WorldPos), Quaternion.CreateFromAxisAngle(Vector3.UnitY, entry.LastSnapshot.YawRadians), Vector3.One);
            AppearanceFact bodyFact = new(entry.ObjectId, false, 0, bodyTransform, bodyLook, true, RenderLayer.Scene);
            PropAttachment attachment = HeldProp.Attach(propId, entry.ObjectId, propLook, prop.CarryGrip);
            engine.Graphics.PublishChanges(new(
                new[] { bodyFact, attachment.Fact },
                ReadOnlyMemory<ulong>.Empty,
                new[] { attachment.JointAttachment }));
            entry.PropHung = true;
        }
    }

    /// <summary>Emits <see cref="AppearanceFact"/> records for every ready visible resident and any attached held prop in the active town.</summary>
    internal AppearanceFact[] Facts(bool visible)
    {
        if (disposed || !visible || (residents.Count == 0 && Fittings.Count == 0))
        {
            foreach (ResidentBody entry in residents.Values)
            {
                entry.InSnapshot = false;
                entry.PropHung = false;
            }
            return [];
        }

        List<AppearanceFact> facts = new((residents.Count + Fittings.Count) * 2);
        Fittings.AddFacts(facts);
        foreach (ResidentBody entry in residents.Values)
        {
            if (!entry.Ready || entry.Appearance is not Appearance appearance)
            {
                entry.InSnapshot = false;
                entry.PropHung = false;
                continue;
            }

            Transform bodyTransform = entry.Footwork is { Initialized: true }
                ? entry.GroundedTransform
                : new Transform(toLocal(entry.LastSnapshot.WorldPos), Quaternion.CreateFromAxisAngle(Vector3.UnitY, entry.LastSnapshot.YawRadians), Vector3.One);
            facts.Add(new AppearanceFact(entry.ObjectId, false, 0, bodyTransform, appearance, true, RenderLayer.Scene));
            if (entry.PropHung && entry.HeldProp is PersonHeldPropBinding prop && entry.HeldPropObjectId is ulong propId
                && heldProps.TryGetAppearance(prop.ContentPath) is Appearance propLook)
            {
                facts.Add(HeldProp.Attach(propId, entry.ObjectId, propLook, prop.CarryGrip).Fact);
            }
            entry.InSnapshot = true;
        }

        return [.. facts];
    }

    /// <summary>
    /// Creates animation instances for newly published bodies, drives the 3-tier townsfolk animation stack +
    /// <see cref="PlantedLegs"/> / <see cref="MotionBank"/> / <see cref="RigTwist"/> poses, and disposes retired
    /// resources safely after the snapshot (#11641, #11720, #13421).
    /// </summary>
    internal void AfterAppearanceSnapshot(bool drawn, double deltaSeconds = 1d / 60d)
    {
        if (disposed) return;

        // 1. Safely dispose retired instances/appearances/meshes now that the published snapshot no longer references them.
        FlushRetired();

        double dt = Math.Clamp(deltaSeconds, 0d, 0.25d);
        pendingDeltaSeconds = drawn ? (float)dt : 0f;
        if (drawn) Ragdolls.Step((float)dt);
        Fittings.AfterSnapshot(drawn ? dt : 0);
        if (!ResourcesReady) return;
        if (drawn) animClockSeconds += dt;

        float animDistSq = animations.Defaults.AnimateDistanceMetres * animations.Defaults.AnimateDistanceMetres;
        float lookMaxDist = animations.PoseControls.LookAtMaxDistanceMetres;
        float lookMaxDistSq = lookMaxDist * lookMaxDist;

        // 2. Drive 3-tier animation ONLY for bodies currently drawn and within AnimateDistanceMetres.
        foreach (ResidentBody entry in residents.Values)
        {
            if (!entry.Ready || entry.Appearance is not Appearance appearance) continue;

            if (!drawn || !entry.InSnapshot)
            {
                PauseEntry(entry);
                continue;
            }

            // Whoever is down lies there however far away they are seen from.
            if (entry.LastSnapshot.State is TownPersonState.Down or TownPersonState.Rising)
            {
                entry.Instance ??= engine.Animation.CreateInstance(new AnimationInstanceRequest(appearance, entry.ObjectId));
                ShowFallen(entry);
                continue;
            }

            float distSq = Vector3.DistanceSquared(entry.LastSnapshot.WorldPos, lastPlayerWorldPos);
            if (distSq > animDistSq)
            {
                PauseEntry(entry);
                continue;
            }

            entry.Instance ??= engine.Animation.CreateInstance(new AnimationInstanceRequest(appearance, entry.ObjectId));

            // Advance periodic idle variation timer so anchored townsfolk naturally shift posture over time.
            bool walking = entry.LastSnapshot.State == TownPersonState.Walking
                && entry.LastSnapshot.Stride >= WalkStrideThreshold;
            if (!string.Equals(entry.LastActivity, entry.LastSnapshot.Activity, StringComparison.Ordinal))
            {
                entry.LastActivity = entry.LastSnapshot.Activity;
                entry.NextIdleVariationAt = animClockSeconds + NextIdleVariationDuration(entry.PersonId, entry.IdleVariantEpoch);
            }
            else if (!walking && animClockSeconds >= entry.NextIdleVariationAt)
            {
                entry.IdleVariantEpoch++;
                entry.NextIdleVariationAt = animClockSeconds + NextIdleVariationDuration(entry.PersonId, entry.IdleVariantEpoch);
            }

            // Tier 1: Declarative base full-body clip playback with smooth FadeSeconds crossfade.
            CivilianMotionTestOverride? testOverride = GetMotionTestOverride(entry.PersonId);
            (string desiredClip, float desiredSpeed, float fadeSeconds) = SelectClip(
                entry.LastSnapshot, animations, entry.IdleVariantEpoch, holdingProp: entry.HeldProp.HasValue);
            if (!string.IsNullOrWhiteSpace(testOverride?.ActivityOrClip)
                && animations.Clips.Contains(testOverride.ActivityOrClip, StringComparer.Ordinal))
            {
                desiredClip = testOverride.ActivityOrClip;
            }
            else if (testOverride?.State is CivilianMotionState forcedState)
            {
                desiredClip = forcedState switch
                {
                    CivilianMotionState.Walking => ClipWalk,
                    CivilianMotionState.Working => ClipWork,
                    CivilianMotionState.Sheltering => ClipCrossedArms,
                    CivilianMotionState.Fallen => ClipFall,
                    _ => ClipIdle,
                };
                desiredSpeed = 1f;
            }
            float quantizedSpeed = MathF.Round(desiredSpeed / SpeedQuantizeStep) * SpeedQuantizeStep;
            bool changed = !entry.Playing
                || !string.Equals(entry.PlayingClip, desiredClip, StringComparison.Ordinal)
                || MathF.Abs(entry.PlayingSpeed - quantizedSpeed) >= SpeedQuantizeStep;

            if (changed)
            {
                float phase = entry.Playing ? 0f : (float)TownPopulation.Unit($"clip-phase|{entry.PersonId.Value}");
                float fade = entry.Playing ? fadeSeconds : 0f;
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

            // Tier 2: Masked upper-body override / additive posture layers via SetLayers.
            UpdateLayers(entry, walking, distSq <= lookMaxDistSq, testOverride);

            // Tier 3: Grounded PlantedLegs IK + distance-gated head/neck look-at + RigTwist via SetPose.
            UpdatePoseAndLookAt(entry, distSq, lookMaxDist, (float)dt, testOverride);
        }
    }

    /// <summary>
    /// Reserved 3D portrait seam (#11641, settled by Patch 2026-12-12): builds a <see cref="CharacterLod.Medium"/>
    /// body with the 8 facial expression morph targets and eyeballs ready for <see cref="ApplyPortrait"/>.
    /// Caller owns the returned <see cref="CharacterBody.Mesh"/> resource.
    /// </summary>
    internal CharacterBody? CreatePortraitBody(PersonRecord person, bool withGarments = true) =>
        CreatePortraitBody(person, withGarments, currentWeatherTier);

    /// <summary>Builds a weather-modulated <see cref="CharacterLod.Medium"/> 3D portrait body from continuous <see cref="EnvironmentChannels"/> (#11712).</summary>
    internal CharacterBody? CreatePortraitBody(PersonRecord person, bool withGarments, EnvironmentChannels weather) =>
        CreatePortraitBody(person, withGarments, PeopleWeatherClothing.Resolve(weather));

    /// <summary>Builds a weather-modulated <see cref="CharacterLod.Medium"/> 3D portrait body for an explicit <see cref="ClothingWeatherTier"/> (#11712).</summary>
    internal CharacterBody? CreatePortraitBody(PersonRecord person, bool withGarments, ClothingWeatherTier weatherTier)
    {
        ArgumentNullException.ThrowIfNull(person);
        if (disposed || !EnsureResourcesLoaded() || bundle is not CharacterBundleHandle b || clipPack is not RenderResource pack)
            return null;

        byte[] recipe = PersonRecipeBuilder.BuildUtf8(person, archetypes, withGarments, weatherTier, Fittings.DrawnFor(person.Id));
        CharacterBody body = engine.Characters.CreateBody(
            new CharacterBodyRequest(b, recipe, CharacterLod.Medium, pack, PortraitSkinTextureSize, Nearest: true, Deferred: false, SoftSlots: "", SolvedSlots: ""));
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
        $"animating={AnimatingCount} clips={animations.Clips.Length} layered={LayeredCount} lookAt={LookAtCount} " +
        $"failed={FailedBodyCount} overlay={overlayLoaded} fitted={Fittings.Count} " +
        $"motionBank={Wardrobe.MotionBankLoaded} planted={PlantedCount} footfalls={TotalFootfalls} " +
        $"{Ragdolls.Readout()} bundle={(ResourcesReady ? "open" : initError ?? "unopened")}");

    public void Dispose()
    {
        if (disposed) return;
        RetireAll();
        FlushRetired();
        Fittings.Dispose();
        Ragdolls.Dispose();
        Wardrobe.Dispose();
        heldProps.Dispose();
        idPool.Clear();
        motionOverrides.Clear();
        globalMotionOverride = null;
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
            using ContentReference clipsRef = engine.Content.OpenReference(new(animations.ClipPackPath));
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

    private bool HasPendingRetiredRecipe(byte[] recipe)
    {
        for (int i = 0; i < retired.Count; i++)
        {
            if (retired[i].Recipe is byte[] old && old.AsSpan().SequenceEqual(recipe))
                return true;
        }

        return false;
    }

    private ResidentBody CreateResidentBody(ActiveTownPersonSnapshot snap, ulong objectId, ClothingWeatherTier weatherTier, byte[] recipe)
    {
        CharacterBodyRequest request = new(
            bundle!.Value, recipe, CharacterLod.Low, clipPack!, CrowdSkinTextureSize, Nearest: true, Deferred: deferredBodies, SoftSlots: "", SolvedSlots: "");
        CharacterBody body = engine.Characters.CreateBody(request);
        PersonHeldPropBinding? propBinding = PersonHeldProps.AssignFor(snap.Person);
        ulong? propObjectId = propBinding is not null
            ? ProductIds.PeopleHeldPropBase + (objectId - ProductIds.PeopleAppearanceBase)
            : null;
        ResidentBody entry = new(snap.Person.Id, objectId, body, snap.Person.RecipeSeed, weatherTier, recipe)
        {
            LastSnapshot = snap,
            LastActivity = snap.Activity,
            NextIdleVariationAt = animClockSeconds + NextIdleVariationDuration(snap.Person.Id, 0),
            HeldProp = propBinding,
            HeldPropObjectId = propObjectId,
        };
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
        foreach (string clip in animations.Clips)
            engine.Animation.FitAnimationClipTranslation(new(built.Mesh, clipPack!, clip, HipsJoint, hipsScale, Vector3.Zero));

        // Cache clip, joint, PlantedLegs, and RigTwist data once per ready body so hot paths allocate nothing.
        CacheRigIndices(entry, built.Mesh);

        entry.Appearance = engine.Animation.CreateAnimatedMeshAppearance(new(built.Mesh));
        entry.Ready = true;
    }

    private void CacheRigIndices(ResidentBody entry, RenderResource mesh)
    {
        Dictionary<string, uint> jointByName = new(StringComparer.Ordinal);
        ReadOnlySpan<AnimationJointInfo> joints = engine.Animation.ReadJoints(mesh).Span;
        for (int i = 0; i < joints.Length; i++)
            jointByName[joints[i].Id] = (uint)i;

        if (jointByName.TryGetValue(NeckJointName, out uint neck)) entry.NeckJoint = neck;
        if (jointByName.TryGetValue(HeadJointName, out uint head)) entry.HeadJoint = head;

        entry.Twists = CivilianRigTwists.ResolvePresent(joints);

        Dictionary<string, uint> clipByName = new(StringComparer.Ordinal);
        ReadOnlySpan<AnimationClipInfo> clips = engine.Animation.ReadClips(mesh).Span;
        for (int i = 0; i < clips.Length; i++)
            clipByName[clips[i].Name] = (uint)i;

        // Build PlantedLegs + Steps + Footwork.Footsteps when the Mixamo leg bones and walk/idle clips are present (#13421).
        if (jointByName.ContainsKey(MixamoLeftLeg.Thigh) && jointByName.ContainsKey(MixamoLeftLeg.Calf)
            && jointByName.ContainsKey(MixamoLeftLeg.Foot) && jointByName.ContainsKey(MixamoLeftLeg.Ball!)
            && jointByName.ContainsKey(MixamoRightLeg.Thigh) && jointByName.ContainsKey(MixamoRightLeg.Calf)
            && jointByName.ContainsKey(MixamoRightLeg.Foot) && jointByName.ContainsKey(MixamoRightLeg.Ball!)
            && clipByName.ContainsKey(ClipIdle) && clipByName.ContainsKey(ClipWalk))
        {
            try
            {
                PlantedLegs legs = PlantedLegs.Of(engine.Animation, mesh, MixamoLeftLeg, MixamoRightLeg, ClipIdle, ClipWalk);
                HipsInClip standHips = legs.HipsIn(engine.Animation, mesh, ClipIdle);
                HipsInClip walkHips = legs.HipsIn(engine.Animation, mesh, ClipWalk);
                Stride? runStride = clipByName.ContainsKey(ClipHurry)
                    ? legs.RunIn(engine.Animation, mesh, ClipHurry)
                    : null;
                entry.Legs = legs;
                entry.StandHips = standHips;
                entry.WalkHips = walkHips;
                entry.CurrentHips = legs.Hips;
                entry.Footwork = new CivilianFootworkState(legs.Stride, new StepsTuning(), runStride, surfaceAt);
            }
            catch (Exception ex) when (ex is EngineCallException or InvalidOperationException or KeyNotFoundException)
            {
                entry.Legs = null;
                entry.Footwork = null;
            }
        }

        if (animations.Layers.Count == 0) return;

        Dictionary<string, ResolvedLayer> resolved = new(StringComparer.Ordinal);
        foreach (PeopleAnimationLayerSpec spec in animations.Layers.Values)
        {
            if (!clipByName.TryGetValue(spec.ClipId, out uint clipIdx)) continue;
            List<AnimationJointWeight> weights = [];
            foreach (KeyValuePair<string, float> kv in spec.JointWeights)
            {
                if (jointByName.TryGetValue(kv.Key, out uint jIdx))
                    weights.Add(new AnimationJointWeight(jIdx, kv.Value));
            }

            resolved[spec.Id] = new ResolvedLayer(
                spec.Id,
                clipIdx,
                spec.Mode == PeopleAnimationLayerMode.Additive,
                spec.Weight,
                spec.ReferenceTime,
                [.. weights]);
        }

        entry.Layers = resolved;
    }

    private void UpdateParahumanGroundPlacement(ResidentBody entry, float deltaSeconds)
    {
        Vector3 localPos = toLocal(entry.LastSnapshot.WorldPos);
        float yaw = entry.LastSnapshot.YawRadians;
        bool fallen = entry.LastSnapshot.State is TownPersonState.Down or TownPersonState.Rising;

        if (fallen || entry.Footwork is null || entry.Legs is null || entry.StandHips is null || entry.WalkHips is null)
        {
            if (fallen) entry.WasFallen = true;
            entry.GroundedTransform = new Transform(localPos, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), Vector3.One);
            return;
        }

        if (!entry.Footwork.Initialized || entry.WasFallen)
        {
            entry.Footwork.Appear(localPos, yaw);
            entry.WasFallen = false;
        }
        else if (deltaSeconds > 0f)
        {
            FootstepPosture posture = new()
            {
                MoveSpeed = MathF.Max(0f, entry.LastSnapshot.Stride),
                Encumbrance = entry.HeldProp.HasValue ? 0.15f : 0f,
            };
            int emitted = entry.Footwork.Step(localPos, yaw, deltaSeconds, posture, footfallScratch);
            if (onFootfall is not null)
            {
                for (int i = 0; i < emitted; i++)
                    onFootfall(entry.PersonId, footfallScratch[i]);
            }
        }

        OfFeet<Vector3> hips = HipsInClip.Mix(
            entry.StandHips.At((float)((animClockSeconds * 0.5) % 1.0)),
            entry.WalkHips.At(entry.Footwork.Phase),
            entry.Footwork.Walks);
        entry.CurrentHips = hips;

        Transform placed = new(
            entry.Footwork.LocalFeet,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, entry.Footwork.ModelYaw),
            Vector3.One);
        float lower = entry.Legs.Lower(entry.Footwork.Steps, placed, hips);
        if (!float.IsFinite(lower)) lower = 0f;
        entry.GroundedTransform = placed with { Translation = placed.Translation - Vector3.UnitY * lower };
    }

    private void UpdateLayers(ResidentBody entry, bool walking, bool nearby, CivilianMotionTestOverride? testOverride)
    {
        if (entry.Instance is null || entry.Layers is null) return;

        string? desiredId = entry.RequestedLayerId;
        float weightScale = entry.RequestedLayerWeight;
        float timeSeconds = entry.RequestedLayerTime;

        if (desiredId is null && testOverride is not null)
        {
            if (!string.IsNullOrWhiteSpace(testOverride.LayerId) && entry.Layers.ContainsKey(testOverride.LayerId))
            {
                desiredId = testOverride.LayerId;
                weightScale = Math.Clamp(testOverride.LayerWeight, 0f, 1f);
                timeSeconds = (float)(animClockSeconds % 4.0);
            }
            else if (testOverride.State is CivilianMotionState forcedState
                && CivilianMotionPolicy.ResolveParahumanLayerId(forcedState, animations) is string mappedLayer)
            {
                desiredId = mappedLayer;
                weightScale = Math.Clamp(testOverride.LayerWeight, 0f, 1f);
                timeSeconds = (float)(animClockSeconds % 4.0);
            }
        }

        if (entry.LastSnapshot.Flinch > 0f && entry.Layers.ContainsKey(FlinchLayerId))
        {
            desiredId = FlinchLayerId;
            weightScale = MathF.Min(1f, entry.LastSnapshot.Flinch * 2f);
            timeSeconds = (1f - entry.LastSnapshot.Flinch) * TownPeopleSim.FlinchSeconds;
        }

        // When no explicit gameplay layer is requested, apply a subtle additive breathing/posture layer on nearby anchored idles.
        if (desiredId is null && nearby && !walking && entry.PlayingClip is ClipIdle or ClipRelaxedIdle
            && entry.Layers.ContainsKey(AmbientBreatheLayerId))
        {
            desiredId = AmbientBreatheLayerId;
            weightScale = 1f;
            float phaseOffset = (float)(TownPopulation.Unit($"layer-phase|{entry.PersonId.Value}") * 6.0);
            timeSeconds = (float)((animClockSeconds + phaseOffset) % 9.5);
        }

        if (desiredId is not null && entry.Layers.TryGetValue(desiredId, out ResolvedLayer? layer))
        {
            float w = Math.Clamp(layer.Weight * weightScale, 0f, 1f);
            layerScratch[0] = new AnimationClipLayer(
                layer.ClipIndex,
                timeSeconds,
                false,
                w,
                layer.Additive,
                layer.ReferenceTime,
                0U,
                (uint)layer.JointWeights.Length);
            engine.Animation.SetLayers(new AnimationLayersRequest(entry.Instance, layerScratch, layer.JointWeights));
            entry.ActiveLayerId = desiredId;
        }
        else if (entry.ActiveLayerId is not null)
        {
            engine.Animation.SetLayers(new AnimationLayersRequest(
                entry.Instance, ReadOnlyMemory<AnimationClipLayer>.Empty, ReadOnlyMemory<AnimationJointWeight>.Empty));
            entry.ActiveLayerId = null;
        }
    }

    private void UpdatePoseAndLookAt(ResidentBody entry, float distSq, float maxDist, float dt, CivilianMotionTestOverride? testOverride = null)
    {
        if (entry.Instance is null) return;

        int ikCount = 0;
        int overrideCount = 0;
        bool bypassStationaryLegIk = testOverride?.State == CivilianMotionState.Walking
            && (entry.Footwork is null || entry.Footwork.Walks < 0.05f);
        if (!bypassStationaryLegIk && entry.Legs is not null && entry.Footwork is { Initialized: true })
        {
            overrideCount = entry.Legs.Pose(
                entry.Footwork.Steps,
                entry.GroundedTransform,
                entry.CurrentHips,
                weight: 1f,
                legIkScratch,
                poseOverrideScratch,
                out ikCount);
        }

        bool lookAtNow = false;
        if (entry.HeadJoint is uint headJoint)
        {
            PeoplePoseControlsSpec cfg = animations.PoseControls;
            float targetWeight = 0f;
            float targetYaw = 0f;
            float targetPitch = 0f;

            if (maxDist > 0f && distSq <= maxDist * maxDist && distSq > 0.04f)
            {
                Vector3 toPlayer = lastPlayerWorldPos - entry.LastSnapshot.WorldPos;
                float dist = MathF.Sqrt(distSq);
                float sinY = MathF.Sin(entry.LastSnapshot.YawRadians);
                float cosY = MathF.Cos(entry.LastSnapshot.YawRadians);
                // Local +Z is forward (sinY, cosY); local +X is character-left (cosY, -sinY).
                float fwdDot = (toPlayer.X * sinY) + (toPlayer.Z * cosY);
                float leftDot = (toPlayer.X * cosY) - (toPlayer.Z * sinY);
                float relYawRad = MathF.Atan2(leftDot, fwdDot);
                float engageRad = LookAtEngageFovDegrees * (MathF.PI / 180f);

                if (MathF.Abs(relYawRad) <= engageRad)
                {
                    float maxYawRad = cfg.LookAtMaxYawDegrees * (MathF.PI / 180f);
                    float maxPitchRad = cfg.LookAtMaxPitchDegrees * (MathF.PI / 180f);
                    float horiz = MathF.Sqrt((toPlayer.X * toPlayer.X) + (toPlayer.Z * toPlayer.Z));
                    float dy = (lastPlayerWorldPos.Y + cfg.LookAtEyeHeightMetres) - (entry.LastSnapshot.WorldPos.Y + cfg.LookAtEyeHeightMetres);
                    targetYaw = Math.Clamp(relYawRad, -maxYawRad, maxYawRad);
                    targetPitch = Math.Clamp(-MathF.Atan2(dy, MathF.Max(horiz, 0.25f)), -maxPitchRad, maxPitchRad);

                    float distFade = dist <= cfg.LookAtFadeStartMetres
                        ? 1f
                        : Math.Clamp((maxDist - dist) / MathF.Max(0.1f, maxDist - cfg.LookAtFadeStartMetres), 0f, 1f);
                    float fovFade = 1f - Math.Clamp((MathF.Abs(relYawRad) - maxYawRad) / MathF.Max(0.1f, engageRad - maxYawRad), 0f, 1f);
                    targetWeight = distFade * fovFade;
                }
            }

            float alpha = dt <= 0f ? 1f : 1f - MathF.Exp(-LookAtSmoothRate * dt);
            entry.LookAtWeight += (targetWeight - entry.LookAtWeight) * alpha;
            entry.LookAtYawRad += (targetYaw - entry.LookAtYawRad) * alpha;
            entry.LookAtPitchRad += (targetPitch - entry.LookAtPitchRad) * alpha;

            if (entry.LookAtWeight > LookAtActiveEpsilon)
            {
                if (entry.NeckJoint is uint neck && cfg.LookAtNeckWeight > 0f && overrideCount < poseOverrideScratch.Length)
                {
                    Quaternion qNeck = Quaternion.CreateFromAxisAngle(Vector3.UnitY, entry.LookAtYawRad * cfg.LookAtNeckWeight)
                        * Quaternion.CreateFromAxisAngle(Vector3.UnitX, entry.LookAtPitchRad * cfg.LookAtNeckWeight);
                    poseOverrideScratch[overrideCount++] = JointOverride.AddLocalRotation(neck, qNeck, entry.LookAtWeight);
                }

                if (cfg.LookAtHeadWeight > 0f && overrideCount < poseOverrideScratch.Length)
                {
                    Quaternion qHead = Quaternion.CreateFromAxisAngle(Vector3.UnitY, entry.LookAtYawRad * cfg.LookAtHeadWeight)
                        * Quaternion.CreateFromAxisAngle(Vector3.UnitX, entry.LookAtPitchRad * cfg.LookAtHeadWeight);
                    poseOverrideScratch[overrideCount++] = JointOverride.AddLocalRotation(headJoint, qHead, entry.LookAtWeight);
                }

                lookAtNow = true;
            }
            else
            {
                entry.LookAtWeight = 0f;
            }
        }

        entry.LookAtApplied = lookAtNow;

        if (ikCount > 0 || overrideCount > 0 || entry.Twists.Length > 0)
        {
            engine.Animation.SetPose(new AnimationPoseRequest(
                entry.Instance,
                ikCount > 0 ? legIkScratch.AsMemory(0, ikCount) : ReadOnlyMemory<TwoBoneIk>.Empty,
                overrideCount > 0 ? poseOverrideScratch.AsMemory(0, overrideCount) : ReadOnlyMemory<JointOverride>.Empty,
                entry.Twists.Length > 0 ? entry.Twists : ReadOnlyMemory<JointTwist>.Empty));
            entry.PoseApplied = true;
        }
        else if (entry.PoseApplied)
        {
            engine.Animation.SetPose(new AnimationPoseRequest(
                entry.Instance, ReadOnlyMemory<TwoBoneIk>.Empty, ReadOnlyMemory<JointOverride>.Empty));
            entry.PoseApplied = false;
        }
    }

    private double NextIdleVariationDuration(PersonId id, int epoch)
    {
        double lo = animations.Defaults.IdleVariationMinSeconds;
        double hi = animations.Defaults.IdleVariationMaxSeconds;
        double u = TownPopulation.Unit($"idle-dur|{id.Value}|{epoch}");
        return lo + ((hi - lo) * u);
    }

    private void PauseEntry(ResidentBody entry)
    {
        if (entry.Instance is null) return;
        if (entry.Playing)
        {
            engine.Animation.SetPlayback(new AnimationPlaybackRequest(
                entry.Instance, AnimationPlaybackKind.Stop, "", AnimationLoopMode.Once, 1f, 0f, false, 0f, false, 0f));
            entry.Playing = false;
            entry.PlayingClip = null;
        }

        ClearLayersAndLook(entry);
    }

    /// <summary>
    /// Shows someone as far down as they are (#12612): they fall out of what they were doing, by the clip itself, and are
    /// held at every other moment, lying or on the way up.
    /// </summary>
    private void ShowFallen(ResidentBody entry)
    {
        ClearLayersAndLook(entry);
        ActiveTownPersonSnapshot now = entry.LastSnapshot;
        bool shown = entry.Playing && entry.PlayingClip == ClipFall;
        if (shown && (entry.FallsByItself ? now.State == TownPersonState.Down : entry.ShownFallen == now.Fallen)) return;
        if (now.State == TownPersonState.Down && entry.Playing && !shown)
        {
            engine.Animation.SetPlayback(new AnimationPlaybackRequest(
                entry.Instance!, AnimationPlaybackKind.Play, ClipFall, AnimationLoopMode.Once, 1f, 1f, true, FallFadeSeconds, false, now.Fallen));
            entry.FallsByItself = true;
        }
        else
        {
            engine.Animation.SetPlayback(new AnimationPlaybackRequest(
                entry.Instance!, AnimationPlaybackKind.Sample, ClipFall, AnimationLoopMode.Once, 0f, 1f, false, 0f, false, now.Fallen));
            entry.FallsByItself = false;
        }

        entry.ShownFallen = now.Fallen;
        entry.Playing = true;
        entry.PlayingClip = ClipFall;
        entry.PlayingSpeed = 1f;
    }

    private void ClearLayersAndLook(ResidentBody entry)
    {
        if (entry.ActiveLayerId is not null)
        {
            engine.Animation.SetLayers(new AnimationLayersRequest(
                entry.Instance!, ReadOnlyMemory<AnimationClipLayer>.Empty, ReadOnlyMemory<AnimationJointWeight>.Empty));
            entry.ActiveLayerId = null;
        }

        if (entry.LookAtApplied || entry.PoseApplied)
        {
            engine.Animation.SetPose(new AnimationPoseRequest(
                entry.Instance!, ReadOnlyMemory<TwoBoneIk>.Empty, ReadOnlyMemory<JointOverride>.Empty));
            entry.LookAtWeight = 0f;
            entry.LookAtApplied = false;
            entry.PoseApplied = false;
        }
    }

    private void RetireAll()
    {
        Fittings.ClearVisible();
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
            Recipe = entry.Recipe,
        });
        entry.Instance = null;
        entry.Appearance = null;
        entry.InSnapshot = false;
        entry.Playing = false;
        entry.ActiveLayerId = null;
        entry.LookAtApplied = false;
        entry.PoseApplied = false;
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

    /// <summary>Backwards-compatible clip selector delegating to <see cref="PeopleAnimationsConfig.Default"/>.</summary>
    internal static (string ClipId, float Speed) SelectClip(ActiveTownPersonSnapshot snap)
    {
        (string clip, float speed, _) = SelectClip(snap, PeopleAnimationsConfig.Default, variantEpoch: 0);
        return (clip, speed);
    }

    /// <summary>Selects a declarative lowercase clip ID, speed, and crossfade duration purely from live state &amp; <c>animations.json</c> (zero role branching).</summary>
    internal static (string ClipId, float Speed, float FadeSeconds) SelectClip(
        ActiveTownPersonSnapshot snap,
        PeopleAnimationsConfig config,
        int variantEpoch,
        bool holdingProp = false)
    {
        if (snap.State == TownPersonState.Walking && snap.Stride >= WalkStrideThreshold)
        {
            string locoKey = snap.Stride >= config.Defaults.HurryStrideThreshold && config.States.ContainsKey("locomotion.hurry")
                ? "locomotion.hurry"
                : snap.Activity == "stroll"
                    ? "locomotion.stroll"
                    : "locomotion.walk";
            PeopleAnimationStateSpec state = config.States[locoKey];
            string clip = PickWeightedClip(state.Choices, TownPopulation.Unit($"loco-clip|{snap.Person.Id.Value}|{locoKey}"), excludeClip: null);
            float speed = Math.Clamp(locoKey == "locomotion.hurry" ? snap.Stride / RunningClipStride : 0.65f + (snap.Stride * 0.55f), state.MinRate, state.MaxRate);
            return (clip, speed, state.FadeSeconds);
        }

        string idleKey = $"idle.{snap.Activity}";
        if (!config.States.TryGetValue(idleKey, out PeopleAnimationStateSpec? idleState))
            idleState = config.States["idle.default"];

        double pick = TownPopulation.Unit($"idle-clip|{snap.Person.Id.Value}|{snap.Activity}|{variantEpoch}");
        string idleClip = PickWeightedClip(idleState.Choices, pick, excludeClip: holdingProp ? ClipCrossedArms : null);
        float rate = idleState.MinRate + ((float)TownPopulation.Unit($"idle-rate|{snap.Person.Id.Value}|{variantEpoch}") * (idleState.MaxRate - idleState.MinRate));
        return (idleClip, rate, idleState.FadeSeconds);
    }

    private static string PickWeightedClip(PeopleAnimationChoice[] choices, double unit, string? excludeClip)
    {
        double total = 0;
        for (int i = 0; i < choices.Length; i++)
        {
            if (excludeClip is not null && string.Equals(choices[i].ClipId, excludeClip, StringComparison.Ordinal))
                continue;
            total += choices[i].Weight;
        }
        if (total <= 0) return choices[0].ClipId;
        double target = Math.Clamp(unit, 0d, 0.9999999d) * total;
        double acc = 0;
        for (int i = 0; i < choices.Length; i++)
        {
            if (excludeClip is not null && string.Equals(choices[i].ClipId, excludeClip, StringComparison.Ordinal))
                continue;
            acc += choices[i].Weight;
            if (target <= acc) return choices[i].ClipId;
        }

        return choices[^1].ClipId;
    }
}
