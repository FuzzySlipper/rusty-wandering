using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Developing;
using RustyWorlds.Handling;
using RustyWorlds.Noticing;
using RustyWorlds.Playing;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Noticing;

/// <summary>Snapshot of the player as a subject for shared <see cref="RustyWorlds.Noticing.Noticing"/>.</summary>
internal readonly record struct NoticingPlayerSnapshot(
    string Place,
    Vector3 LocalFeet,
    Vector3 WorldFeet,
    float SpeedMetresPerSecond,
    bool Crouched,
    float Light,
    bool SporeMarked,
    bool InMist,
    bool Hidden);

/// <summary>Snapshot of one awake creature participating in shared <see cref="RustyWorlds.Noticing.Noticing"/>.</summary>
internal readonly record struct NoticingCreatureEntry(
    int CreatureId,
    ActorId ActorId,
    string KindId,
    string Place,
    Vector3 LocalFeet,
    Vector3 LocalEye,
    Vector3 WorldFeet,
    Vector3 Forward,
    BodySize Body,
    bool Looks,
    bool Keen,
    bool IsResting,
    bool IsFogFoe,
    bool IsPuzzle,
    bool TakesSides,
    float SightRange,
    float WakeRange,
    Vector2? Upwind,
    float DownwindShare,
    bool IsRooted = false);

/// <summary>Snapshot of one awake grazing wildlife member participating in shared <see cref="RustyWorlds.Noticing.Noticing"/>.</summary>
internal readonly record struct NoticingWildlifeEntry(
    string HerdKey,
    int Number,
    string KindId,
    ActorId ActorId,
    Vector3 LocalFeet,
    Vector3 WorldFeet,
    Vector3 Forward,
    BodySize Body,
    float NoticeMetres,
    float ActMetres,
    bool IsAlert);

/// <summary>Snapshot of one active town resident participating in shared <see cref="RustyWorlds.Noticing.Noticing"/>.</summary>
internal readonly record struct NoticingPersonEntry(
    PersonId PersonId,
    string FullName,
    ActorId ActorId,
    Vector3 LocalFeet,
    Vector3 WorldFeet,
    Vector3 Forward,
    BodySize Body,
    bool Indoors,
    bool Down,
    bool IsKeeper,
    bool IsAfraid);

/// <summary>
/// Single shared owner of Rusty Worlds' <see cref="RustyWorlds.Noticing.Noticing"/>,
/// <see cref="Knowledge"/>, <see cref="Traces"/>, <see cref="NoticingOverlay"/>,
/// <see cref="WhatTheySense"/>, and <see cref="WhatTheyKnow"/> across Wandering Years (#13112, <c>docs/noticing.md</c>).
///
/// Unifies sight, hearing, suspicion, traces, and witness knowledge across creatures, wildlife, and townsfolk
/// on top of <see cref="WorldBarriers"/> (rock, walls, shut doors from #13108), black-powder/indoor smoke cover,
/// and Engine <c>WeatherAir</c> (<see cref="RustyWorlds.Weather.WeatherHides"/>).
/// </summary>
internal sealed class WanderingNoticingModule : IProductModule, INoticingRules, IDisposable
{
    private const float PlayerRadiusMetres = WanderingNoticingIds.PlayerRadiusMetres;
    private const float PlayerHeightMetres = WanderingNoticingIds.PlayerStandingHeightMetres;
    private const float CrouchHeightMetres = WanderingNoticingIds.PlayerCrouchedHeightMetres;
    private const float TraceRadiusMetres = 0.25f;
    private const float TraceHeightMetres = 0.35f;
    private const float TownWitnessAlertRadiusMetres = 40f;
    private const float SubjectTopHeightShare = 0.95f;
    private const float GeometryReachToleranceMetres = 1e-4f;
    private const double AwareEnoughTolerance = 1e-4d;
    private const int MaxTrackedEventPolicies = 64;

    private sealed record SoundReactionPolicy(
        long Happening,
        Vector3 WorldPos,
        string What,
        bool AlertCreatures,
        bool StartleWildlife,
        bool FrightenTown,
        float TownCapMetres,
        HashSet<string> ReactedWatchers);

    private sealed record ShowWitnessPolicy(
        long Happening,
        bool FrightenTown,
        HashSet<string> WitnessedWatchers);

    private readonly WorldBarriers barriers;
    private readonly Func<double> clockSeconds;
    private readonly Func<bool> isOverworld;
    private readonly Func<bool> isNight;
    private readonly Func<WeatherAir> weatherAir;
    private readonly Func<Vector3, Vector3> worldToLocal;
    private readonly Func<Vector3, Vector3> localToWorld;
    private readonly Func<Vector3, Vector3, float>? smokeVisibility;
    private readonly Func<float, bool> smokeHidesTarget;
    private readonly Func<int, Vector3, bool>? doorSealedBetween;
    private readonly Func<ActorId, ActorId, Attitude>? sideAttitude;
    private readonly WorldFrame? frame;
    private readonly ProductSaveSlot<NoticingSaveData>? saveSlot;

    private readonly WanderingKnowingRules knowingRules;
    private readonly Knowledge knowledge;
    private readonly WanderingTownUniformRules uniformRules;
    private readonly Uniforms uniforms;
    private readonly Traces traces;

    private readonly Dictionary<string, NoticingCreatureEntry> creaturesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NoticingWildlifeEntry> wildlifeById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NoticingPersonEntry> peopleById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Trace> activeTracesBySubject = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> displayNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> holderSides = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> sideDisplayNames = new(StringComparer.Ordinal);
    private readonly Dictionary<long, SoundReactionPolicy> pendingSoundPolicies = [];
    private readonly Dictionary<long, ShowWitnessPolicy> pendingShowPolicies = [];
    private readonly List<(Trace Trace, float Left)> foundTraces = [];

    private NoticingPlayerSnapshot currentPlayer;
    private Barriers? boundBarriers;
    private RustyWorlds.Noticing.Noticing? liveNoticing;
    private NoticingOverlay? liveOverlay;
    private long nextHappening = 1;
    private bool started;
    private bool disposed;
    private bool unsaved;
    private bool pendingTownActWatch;
    private long soundsEmitted;
    private long tracesLeft;
    private long witnessesNotified;

    internal WanderingNoticingModule(
        WorldBarriers barriers,
        Func<double> clockSeconds,
        Func<bool> isOverworld,
        Func<bool> isNight,
        Func<WeatherAir> weatherAir,
        Func<Vector3, Vector3> worldToLocal,
        Func<Vector3, Vector3> localToWorld,
        Func<Vector3, Vector3, float>? smokeVisibility = null,
        Func<float, bool>? smokeHidesTarget = null,
        Func<int, Vector3, bool>? doorSealedBetween = null,
        Func<ActorId, ActorId, Attitude>? sideAttitude = null,
        WorldFrame? frame = null,
        IEngineContext? engine = null,
        ProductStore? store = null,
        SaveIdentity? saveIdentity = null)
    {
        this.barriers = barriers ?? throw new ArgumentNullException(nameof(barriers));
        this.clockSeconds = clockSeconds ?? throw new ArgumentNullException(nameof(clockSeconds));
        this.isOverworld = isOverworld ?? throw new ArgumentNullException(nameof(isOverworld));
        this.isNight = isNight ?? throw new ArgumentNullException(nameof(isNight));
        this.weatherAir = weatherAir ?? throw new ArgumentNullException(nameof(weatherAir));
        this.worldToLocal = worldToLocal ?? throw new ArgumentNullException(nameof(worldToLocal));
        this.localToWorld = localToWorld ?? throw new ArgumentNullException(nameof(localToWorld));
        this.smokeVisibility = smokeVisibility;
        this.smokeHidesTarget = smokeHidesTarget ?? WanderingNoticingIds.SmokeHidesTarget;
        this.doorSealedBetween = doorSealedBetween;
        this.sideAttitude = sideAttitude;
        this.frame = frame;

        knowingRules = new WanderingKnowingRules(ResolveDisplayName);
        knowledge = new Knowledge(knowingRules);
        uniformRules = new WanderingTownUniformRules(holderSides, sideDisplayNames);
        uniforms = new Uniforms(knowledge, uniformRules);
        knowingRules.UniformAccountSay = uniforms.Say;
        traces = new Traces(EvaluateTraceRemaining);

        if (engine is not null && store is not null && saveIdentity is SaveIdentity id)
        {
            saveSlot = new ProductSaveSlot<NoticingSaveData>(
                engine, store, SaveManifest.WorldNoticing, new NoticingStateCodec(id));
        }

        if (this.frame is not null)
            this.frame.Rebased += OnFrameRebased;
    }

    // ---- Providers populated by CraftSurviveProduct or test harnesses ----

    /// <summary>Reads the player's current noticing snapshot (local &amp; world feet, speed, light, crouch, spore mark).</summary>
    internal Func<NoticingPlayerSnapshot>? ReadPlayer { get; set; }

    /// <summary>Gathers awake creatures in the active space for shared Noticing.</summary>
    internal Action<List<NoticingCreatureEntry>>? GatherCreatures { get; set; }

    /// <summary>Gathers awake grazing wildlife in the overworld for shared Noticing.</summary>
    internal Action<List<NoticingWildlifeEntry>>? GatherWildlife { get; set; }

    /// <summary>Gathers active town residents in the stood town for shared Noticing.</summary>
    internal Action<List<NoticingPersonEntry>>? GatherPeople { get; set; }

    // ---- Reaction sinks invoked when shared Noticing hears/sees events ----

    /// <summary>Called when a creature becomes suspicious (Uneasy) of the player via shared Noticing: (creatureId, worldSpot, why).</summary>
    internal Action<int, Vector3, string>? OnCreatureSuspicious { get; set; }

    /// <summary>Called when a creature hears a loud sound or becomes alerted via shared Noticing: (creatureId, worldSpot, what).</summary>
    internal Action<int, Vector3, string>? OnCreatureAlerted { get; set; }

    /// <summary>Called when a wildlife animal is startled by a loud sound (gunshot/blast) via shared Noticing: (herdKey, number, worldSpot).</summary>
    internal Action<string, int, Vector3>? OnWildlifeStartled { get; set; }

    /// <summary>Called when a town resident witnesses or hears violence/gunshot/blast via shared Noticing: (personShortHex, how, sawAct).</summary>
    internal Action<string, How, bool>? OnPersonFrightened { get; set; }

    // ---- Live awareness readers for CreatureModule (#13112 R13112-1) and WildlifeModule (#13112 R13112-3) ----

    /// <summary>
    /// Reads shared Noticing's live player awareness for <paramref name="creatureId"/> (#13112 R13112-1).
    /// <paramref name="seeingNow"/> is true only when shared Noticing has reached <see cref="Awareness.Knows"/>
    /// and its last sight look still saw the player (<see cref="Aware.Brought"/> &gt; 0).
    /// </summary>
    internal bool TryReadCreaturePlayerAwareness(int creatureId, out Awareness awareness, out bool seeingNow, out Vector3 lastWhereWorld)
    {
        if (!started || disposed)
        {
            awareness = Awareness.Unaware;
            seeingNow = false;
            lastWhereWorld = default;
            return false;
        }

        Aware? aware = EnsureBound().Of(WanderingNoticingIds.CreatureId(creatureId), WanderingNoticingIds.PlayerId);
        if (aware is null)
        {
            awareness = Awareness.Unaware;
            seeingNow = false;
            lastWhereWorld = default;
            return false;
        }

        awareness = aware.How;
        seeingNow = aware.How == Awareness.Knows && aware.Brought > 0f;
        lastWhereWorld = localToWorld(aware.Where);
        return true;
    }

    /// <summary>
    /// Returns true when grazing animal <paramref name="herdKey"/>#<paramref name="number"/> currently senses
    /// the player through shared Noticing (<see cref="Awareness.Uneasy"/> or <see cref="Awareness.Knows"/>, #13112 R13112-3).
    /// </summary>
    internal bool IsWildlifeAwareOfPlayer(string herdKey, int number)
    {
        if (!started || disposed) return false;
        Aware? aware = EnsureBound().Of(WanderingNoticingIds.WildlifeId(herdKey, number), WanderingNoticingIds.PlayerId);
        return aware is { How: Awareness.Uneasy or Awareness.Knows };
    }

    /// <summary>Notifies shared Noticing that a grazing wildlife animal was struck or closely swung at (#13112 R13112-3).</summary>
    internal void ReportWildlifeStruck(string herdKey, int number)
    {
        if (!started || disposed) return;
        RefreshWorldEntities();
        EnsureBound().Touches(WanderingNoticingIds.WildlifeId(herdKey, number), WanderingNoticingIds.PlayerId, clockSeconds());
        unsaved = true;
    }

    // ---- Public read-only accessors ----

    internal Knowledge Knowledge => knowledge;
    internal Uniforms Uniforms => uniforms;
    internal Traces Traces => traces;
    internal double ClockNow => clockSeconds();
    internal long AllocateHappening() => nextHappening++;
    internal void MarkUnsaved() => unsaved = true;

    /// <summary>Normalizes an owner/community group key into a colon-free <see cref="Uniforms"/> side identifier (#13273).</summary>
    internal static string NormalizeSideId(string side) =>
        string.IsNullOrEmpty(side) ? string.Empty : side.Replace(':', '/');

    /// <summary>Registers a witness/holder's readable name and community/shop side for shared <see cref="Uniforms"/> and <see cref="Knowledge"/> (#13273).</summary>
    internal void RegisterHolderMeta(string holderId, string displayName, string? side)
    {
        if (string.IsNullOrWhiteSpace(holderId)) return;
        if (!string.IsNullOrWhiteSpace(displayName)) displayNames[holderId] = displayName;
        if (!string.IsNullOrWhiteSpace(side)) holderSides[holderId] = NormalizeSideId(side);
    }

    /// <summary>Registers a readable label for an owner/community side in <see cref="Uniforms.Say"/> (#13273).</summary>
    internal void RegisterSideName(string side, string displayName)
    {
        if (string.IsNullOrWhiteSpace(side) || string.IsNullOrWhiteSpace(displayName)) return;
        sideDisplayNames[NormalizeSideId(side)] = displayName;
    }
    internal RustyWorlds.Noticing.Noticing Live => EnsureBound();
    internal bool Unsaved => unsaved;
    internal bool AutosaveManaged { get; set; }
    internal long SoundsEmitted => soundsEmitted;
    internal long TracesLeft => tracesLeft;
    internal long WitnessesNotified => witnessesNotified;
    internal int ActiveWatcherCount => creaturesById.Count + wildlifeById.Count + peopleById.Count;

    /// <summary>Creates the stable delegating <c>"noticing"</c> overlay wrapping <see cref="NoticingOverlay"/> for shared <see cref="Overlays"/>.</summary>
    internal IOverlay CreateOverlay() => new DelegatingNoticingOverlay(this);

    /// <summary>Creates a <see cref="WhatTheySense"/> explainer bound to the live <see cref="RustyWorlds.Noticing.Noticing"/> instance.</summary>
    internal WhatTheySense CreateSenseExplainer(Func<ActorId, string?> watcherForActor) =>
        new(EnsureBound(), watcherForActor, WanderingNoticingIds.PlayerId);

    /// <summary>Creates a <see cref="WhatTheyKnow"/> explainer bound to shared <see cref="Knowledge"/>.</summary>
    internal WhatTheyKnow CreateKnowledgeExplainer(Func<ActorId, string?> holderForActor) =>
        new(knowledge, holderForActor);

    public void Start()
    {
        if (started || disposed) return;
        started = true;
        EnsureBound();
        RestoreFromSave();
    }

    public void Update(ProductStep step)
    {
        if (!started || disposed) return;
        RefreshWorldEntities();
        RustyWorlds.Noticing.Noticing noticing = EnsureBound();
        double now = clockSeconds();
        noticing.Step(now);
        DispatchChanges(noticing.Changes);
    }

    public void Restart()
    {
        creaturesById.Clear();
        wildlifeById.Clear();
        peopleById.Clear();
        activeTracesBySubject.Clear();
        displayNames.Clear();
        holderSides.Clear();
        sideDisplayNames.Clear();
        pendingSoundPolicies.Clear();
        pendingShowPolicies.Clear();
        knowledge.Restore(new KnowledgeState(0, []));
        traces.Restore(new TracesState(0, []));
        liveNoticing?.Restore([]);
        nextHappening = 1;
        soundsEmitted = 0;
        tracesLeft = 0;
        witnessesNotified = 0;
        unsaved = false;
    }

    public void Dispose()
    {
        if (disposed) return;
        if (started && !AutosaveManaged) SaveIfUnsaved();
        disposed = true;
        if (frame is not null) frame.Rebased -= OnFrameRebased;
    }

    /// <summary>Notifies shared <see cref="RustyWorlds.Noticing.Noticing"/> that hours passed at once (sleep, travel, clock jump).</summary>
    internal void OnClockJumped(double nowSeconds)
    {
        if (!started || disposed) return;
        EnsureBound().Passes(nowSeconds);
        unsaved = true;
    }

    /// <summary>Forgets a holder that died or left the world for good.</summary>
    internal void ForgetHolder(string holderId)
    {
        if (string.IsNullOrEmpty(holderId)) return;
        EnsureBound().Forget(holderId);
        knowledge.Forget(holderId);
        unsaved = true;
    }

    // ---- Unified event entry points ----

    /// <summary>Reports player footstep, jump, landing, splash, or melee swing sounds to shared Noticing.</summary>
    internal void ReportPlayerBodySounds(bool footstep, bool sprinting, bool jump, bool land, bool hardLanding, bool splash, bool swung, Vector3 localPos, Vector3 worldPos)
    {
        if (!started || disposed) return;
        float carry = 0f;
        if (swung) carry = MathF.Max(carry, WanderingNoticingIds.MeleeSwingCarryMetres);
        if (footstep)
            carry = MathF.Max(carry, sprinting ? WanderingNoticingIds.RunningStepCarryMetres : WanderingNoticingIds.WalkingStepCarryMetres);
        if (jump) carry = MathF.Max(carry, WanderingNoticingIds.JumpCarryMetres);
        if (land) carry = MathF.Max(carry, WanderingNoticingIds.LandingCarryMetres);
        if (hardLanding) carry = MathF.Max(carry, WanderingNoticingIds.HardLandingCarryMetres);
        if (splash) carry = MathF.Max(carry, WanderingNoticingIds.SplashCarryMetres);
        if (carry <= 0f) return;

        RefreshWorldEntities();
        double now = clockSeconds();
        long happening = nextHappening++;
        Account account = new($"sound:{happening}", WanderingNoticingIds.AccountFootsteps)
        {
            Happening = happening,
            At = now,
            Where = new Spot(CurrentPlaceName(), worldPos),
            Within = 6f,
            Sure = Sure.Fairly,
        };
        EmitSound(new Sound(WanderingNoticingIds.PlayerId, localPos, carry, account), worldPos, now, alertCreatures: carry >= WanderingNoticingIds.RunningStepCarryMetres, startleWildlife: false, frightenTown: false);
    }

    /// <summary>Reports a black-powder firearm shot (sound + muzzle flash + powder trace) to shared Noticing.</summary>
    internal long ReportGunshot(Vector3 localPos, Vector3 worldPos, float powderGrams, string weaponId)
    {
        if (!started || disposed) return 0;
        RefreshWorldEntities();
        double now = clockSeconds();
        long happening = nextHappening++;
        Spot spot = new(CurrentPlaceName(), worldPos);
        Account soundAccount = new($"shot:{happening}", WanderingNoticingIds.AccountShot)
        {
            Happening = happening,
            At = now,
            Where = spot,
            Within = 18f,
            Sure = Sure.Certain,
        };
        Account sightAccount = soundAccount with { By = WanderingNoticingIds.PlayerId, Within = 2f };

        float carry = WanderingNoticingIds.GunshotCarryMetres(powderGrams);
        traces.Leaves(WanderingNoticingIds.TraceShot, now, spot, happening, on: weaponId);
        tracesLeft++;
        RustyWorlds.Noticing.Noticing noticing = EnsureBound();
        HashSet<string> sawWatchers = new(StringComparer.Ordinal);
        pendingTownActWatch = true;
        try
        {
            int beforeShows = noticing.Changes.Count;
            noticing.Shows(WanderingNoticingIds.PlayerId, sightAccount, WanderingNoticingIds.GunflashPlainFactor, now);
            ProcessShowWitnessChanges(noticing, beforeShows, frightenTown: true, sawWatchers);
            pendingShowPolicies[happening] = new ShowWitnessPolicy(happening, FrightenTown: true, sawWatchers);
            PrunePendingPolicies();
            EmitSound(
                new Sound(WanderingNoticingIds.PlayerId, localPos, carry, soundAccount),
                worldPos,
                now,
                alertCreatures: true,
                startleWildlife: true,
                frightenTown: true,
                alreadyReacted: sawWatchers);
        }
        finally
        {
            pendingTownActWatch = false;
        }
        unsaved = true;
        return happening;
    }

    /// <summary>Reports a black-powder blast detonation (sound + crater trace) to shared Noticing.</summary>
    internal long ReportBlast(Vector3 localPos, Vector3 worldPos, float radiusMetres)
    {
        if (!started || disposed) return 0;
        RefreshWorldEntities();
        double now = clockSeconds();
        long happening = nextHappening++;
        Spot spot = new(CurrentPlaceName(), worldPos);
        Account account = new($"blast:{happening}", WanderingNoticingIds.AccountBlast)
        {
            Happening = happening,
            At = now,
            Where = spot,
            Within = 24f,
            Sure = Sure.Certain,
        };

        float carry = WanderingNoticingIds.BlastCarryMetres(radiusMetres);
        traces.Leaves(WanderingNoticingIds.TraceBlast, now, spot, happening);
        tracesLeft++;
        EmitSound(new Sound(WanderingNoticingIds.PlayerId, localPos, carry, account), worldPos, now, alertCreatures: true, startleWildlife: true, frightenTown: true);
        unsaved = true;
        return happening;
    }

    /// <summary>
    /// Reports a blow struck at a town resident (#12612, #13112): the target knows immediately by touch,
    /// while surrounding townsfolk react through shared <see cref="RustyWorlds.Noticing.Noticing"/> sight
    /// and hearing over <see cref="WorldBarriers"/> (walls and shut doors stop eyes and muffle sound!).
    /// </summary>
    internal long ReportTownBlow(PersonId struckId, string struckName, Vector3 struckLocal, Vector3 struckWorld, bool landed)
    {
        if (!started || disposed) return 0;
        RefreshWorldEntities();
        double now = clockSeconds();
        long happening = nextHappening++;
        string struckHolder = WanderingNoticingIds.PersonHolderId(struckId);
        displayNames[struckHolder] = struckName;
        Spot spot = new(CurrentPlaceName(), struckWorld);

        Account seenAct = new($"blow:{happening}", WanderingNoticingIds.AccountStruck)
        {
            Happening = happening,
            Who = struckHolder,
            By = WanderingNoticingIds.PlayerId,
            At = now,
            Where = spot,
            Within = 2f,
            Sure = Sure.Certain,
        };
        Account heardAct = new($"blow:{happening}", WanderingNoticingIds.AccountStruck)
        {
            Happening = happening,
            At = now,
            Where = spot,
            Within = 12f,
            Sure = Sure.Fairly,
        };

        RustyWorlds.Noticing.Noticing noticing = EnsureBound();
        // Victim knows immediately by touch/close swing.
        noticing.Touches(struckHolder, WanderingNoticingIds.PlayerId, now);
        knowledge.Learns(struckHolder, seenAct, landed ? How.Felt : How.Saw, now);
        OnPersonFrightened?.Invoke(struckId.ShortHex, landed ? How.Felt : How.Saw, true);
        witnessesNotified++;

        // Bystanders witness exclusively through shared Noticing.Shows (which applies WorldBarriers,
        // smokeVisibility, WeatherHides, facing, and light) and hear through shared Noticing.Sounds
        // (which applies Hears + Barriers.Heard without identifying the attacker by sight — #13112 R13112-4).
        HashSet<string> sawWatchers = new(StringComparer.Ordinal) { struckHolder };
        pendingTownActWatch = true;
        try
        {
            int beforeShows = noticing.Changes.Count;
            noticing.Shows(WanderingNoticingIds.PlayerId, seenAct, WanderingNoticingIds.TownBlowPlainFactor, now);
            ProcessShowWitnessChanges(noticing, beforeShows, frightenTown: true, sawWatchers);
            pendingShowPolicies[happening] = new ShowWitnessPolicy(happening, FrightenTown: true, sawWatchers);
            PrunePendingPolicies();

            EmitSound(
                new Sound(WanderingNoticingIds.PlayerId, struckLocal + (Vector3.UnitY * 1.1f), WanderingNoticingIds.TownBlowCarryMetres, heardAct),
                struckWorld,
                now,
                alertCreatures: false,
                startleWildlife: false,
                frightenTown: true,
                alreadyReacted: sawWatchers,
                townCapOverride: TownWitnessAlertRadiusMetres);
        }
        finally
        {
            pendingTownActWatch = false;
        }

        unsaved = true;
        return happening;
    }

    /// <summary>Reports a shop counter theft: checks live eyewitnesses strictly via <see cref="RustyWorlds.Noticing.Noticing.Shows"/> and leaves a missing-goods trace (#13112 R13112-4).</summary>
    internal long ReportShopTheft(string shopKey, string shopLabel, Vector3 localCounterPos, Vector3 worldCounterPos, string itemName, int count)
    {
        if (!started || disposed) return 0;
        RefreshWorldEntities();
        double now = clockSeconds();
        long happening = nextHappening++;
        Spot spot = new(CurrentPlaceName(), worldCounterPos);
        string traceOn = WanderingNoticingIds.ShopTraceOn(shopKey);
        traces.Leaves(WanderingNoticingIds.TraceMissingGoods, now, spot, happening, on: traceOn);
        tracesLeft++;

        Account theftAct = new($"theft:{shopKey}:{happening}", WanderingNoticingIds.AccountStolen)
        {
            Happening = happening,
            Who = shopLabel,
            By = WanderingNoticingIds.PlayerId,
            Much = count,
            At = now,
            Where = spot,
            Within = 2f,
            Sure = Sure.Certain,
        };
        RustyWorlds.Noticing.Noticing noticing = EnsureBound();
        HashSet<string> sawWatchers = new(StringComparer.Ordinal);
        pendingTownActWatch = true;
        try
        {
            int beforeShows = noticing.Changes.Count;
            noticing.Shows(WanderingNoticingIds.PlayerId, theftAct, WanderingNoticingIds.TheftPlainFactor, now);
            ProcessShowWitnessChanges(noticing, beforeShows, frightenTown: false, sawWatchers);
            pendingShowPolicies[happening] = new ShowWitnessPolicy(happening, FrightenTown: false, sawWatchers);
            PrunePendingPolicies();
        }
        finally
        {
            pendingTownActWatch = false;
        }

        unsaved = true;
        return happening;
    }

    /// <summary>Mends missing-goods traces for <paramref name="shopKey"/> when daily <c>Flows</c> restock the counter.</summary>
    internal void MendShopTraces(string shopKey)
    {
        if (string.IsNullOrWhiteSpace(shopKey)) return;
        traces.Mend(WanderingNoticingIds.ShopTraceOn(shopKey));
        unsaved = true;
    }

    /// <summary>Leaves a channel-sifter spore trace in shared <see cref="Traces"/>.</summary>
    internal void ReportSporeCloud(int creatureId, Vector3 worldPos)
    {
        if (!started || disposed) return;
        double now = clockSeconds();
        long happening = nextHappening++;
        traces.Leaves(WanderingNoticingIds.TraceSpores, now, new Spot(CurrentPlaceName(), worldPos), happening, on: WanderingNoticingIds.SporeTraceOn(creatureId));
        tracesLeft++;
        unsaved = true;
    }

    /// <summary>Reports a creature pack call as a shared telling <see cref="Sound"/>.</summary>
    internal void ReportPackCall(int callerCreatureId, Vector3 localPos, Vector3 worldPos, float carryMetres)
    {
        if (!started || disposed) return;
        RefreshWorldEntities();
        double now = clockSeconds();
        long happening = nextHappening++;
        string callerId = WanderingNoticingIds.CreatureId(callerCreatureId);
        Account callAccount = new($"pack:{happening}", WanderingNoticingIds.AccountPackCall)
        {
            Happening = happening,
            By = callerId,
            At = now,
            Where = new Spot(CurrentPlaceName(), worldPos),
            Within = 10f,
            Sure = Sure.Certain,
        };
        Sound sound = new(callerId, localPos, MathF.Max(carryMetres, WanderingNoticingIds.DefaultPackCallCarryMetres), callAccount) { Tells = true };
        EnsureBound().Sounds(in sound, now);
        soundsEmitted++;
    }

    /// <summary>Emits a custom diagnostic sound at <paramref name="localPos"/> for <c>craft.noticing.sound</c> and tests.</summary>
    internal long EmitTestSound(Vector3 localPos, Vector3 worldPos, float carryMetres, string label)
    {
        if (!started || disposed) return 0;
        RefreshWorldEntities();
        double now = clockSeconds();
        long happening = nextHappening++;
        Account account = new($"test:{happening}", string.IsNullOrWhiteSpace(label) ? WanderingNoticingIds.AccountHeard : label.Trim())
        {
            Happening = happening,
            At = now,
            Where = new Spot(CurrentPlaceName(), worldPos),
            Within = 8f,
            Sure = Sure.Fairly,
        };
        EmitSound(new Sound(WanderingNoticingIds.PlayerId, localPos, MathF.Max(1f, carryMetres), account), worldPos, now, alertCreatures: true, startleWildlife: carryMetres >= WanderingNoticingIds.WildlifeStartleCarryThreshold, frightenTown: carryMetres >= WanderingNoticingIds.TownAlarmCarryThreshold);
        return happening;
    }

    // ---- Persistence (always calls Traces.Forget(now - MaxTraceLifetimeSeconds) before saving, #13123) ----

    internal NoticingSaveData CaptureSaveData()
    {
        double now = clockSeconds();
        // Mandatory per Worlds 0.1.102-dev (#13123): prune expired traces BEFORE saving so saves never grow unboundedly.
        traces.Forget(now - WanderingNoticingIds.MaxTraceLifetimeSeconds);
        // CreatureModule assigns ephemeral per-session Creature.Id values starting at 1; do not persist
        // ephemeral creature:* noticing minds across restarts so reloaded creatures never inherit stale Looked/Where state.
        IReadOnlyList<Noticer> persistentNoticers = [.. EnsureBound().Read()
            .Where(n => !WanderingNoticingIds.TryParseCreatureId(n.Who, out _))];
        return new NoticingSaveData(
            knowledge.Read(now),
            traces.Read(),
            persistentNoticers,
            nextHappening);
    }

    internal void RestoreSaveData(NoticingSaveData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        knowledge.Restore(data.Knowledge);
        traces.Restore(data.Traces);
        double now = clockSeconds();
        long maxLooked = (long)Math.Floor(now * RustyWorlds.Noticing.Noticing.Often);
        List<Noticer> restored = [];
        for (int i = 0; i < data.Noticers.Count; i++)
        {
            Noticer one = data.Noticers[i];
            if (WanderingNoticingIds.TryParseCreatureId(one.Who, out _)) continue;
            // Guard against any clock rollback/quantization so restored watchers never freeze waiting for Looked to catch up.
            if (one.Looked > maxLooked)
                one = one with { Looked = long.MinValue };
            restored.Add(one);
        }
        EnsureBound().Restore(restored);
        nextHappening = Math.Max(1L, data.NextHappening);
        unsaved = false;
    }

    internal bool SaveIfUnsaved() => !unsaved || SaveNow();

    internal bool SaveNow()
    {
        if (saveSlot is null)
        {
            unsaved = false;
            return true;
        }

        bool saved = saveSlot.Save(CaptureSaveData());
        if (saved) unsaved = false;
        return saved;
    }

    private void RestoreFromSave()
    {
        if (saveSlot is null) return;
        SaveRestoreDecision<NoticingSaveData> restored = saveSlot.Restore();
        if (restored.State is NoticingSaveData loaded)
            RestoreSaveData(loaded);
    }

    // ---- Readouts, inspection, and debug queries ----

    internal string ReadoutStatus()
    {
        RustyWorlds.Noticing.Noticing noticing = EnsureBound();
        double now = clockSeconds();
        foundTraces.Clear();
        traces.Find(now, foundTraces);
        int uneasy = 0, knows = 0;
        foreach (Watcher watcher in noticing.Watching())
        {
            foreach (Aware aware in noticing.Of(watcher.Id))
            {
                if (aware.How == Awareness.Uneasy) uneasy++;
                else if (aware.How == Awareness.Knows) knows++;
            }
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"watchers={ActiveWatcherCount} (creatures={creaturesById.Count}, wildlife={wildlifeById.Count}, people={peopleById.Count}) " +
            $"uneasy={uneasy} knows={knows} lines={noticing.Lines} sounds={soundsEmitted} traces={foundTraces.Count}/{tracesLeft} " +
            $"holders={knowledge.Holders.Count()} witnesses={witnessesNotified}");
    }

    internal string DeveloperNoticingSummary()
    {
        StringBuilder sb = new();
        sb.AppendLine(ReadoutStatus());
        double now = clockSeconds();
        foundTraces.Clear();
        traces.Find(now, foundTraces);
        if (foundTraces.Count > 0)
        {
            sb.AppendLine("Active traces:");
            foreach ((Trace trace, float left) in foundTraces.Take(8))
            {
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"  #{trace.Number} {trace.What} ({left * 100f:F0}% left) at {trace.Where.Feet.X:F1},{trace.Where.Feet.Z:F1}"));
            }
        }

        return sb.ToString().TrimEnd();
    }

    internal string TellKnowledge(string holderQuery)
    {
        string resolved = ResolveHolderQuery(holderQuery);
        IReadOnlyList<string> lines = KnowledgeWords.Tell(knowledge, resolved, clockSeconds());
        return lines.Count == 0
            ? $"{ResolveDisplayName(resolved)} ({resolved}) knows nothing right now."
            : $"{ResolveDisplayName(resolved)} ({resolved}):\n" + string.Join("\n", lines);
    }

    internal string ExplainWhy(string watcherQuery, string subjectQuery)
    {
        RefreshWorldEntities();
        RustyWorlds.Noticing.Noticing noticing = EnsureBound();
        string watcherId = ResolveHolderQuery(watcherQuery);
        string subjectId = string.IsNullOrWhiteSpace(subjectQuery) ? WanderingNoticingIds.PlayerId : ResolveHolderQuery(subjectQuery);
        Reason? reason = noticing.Explain(watcherId, subjectId);
        if (reason is null)
            return $"{ResolveDisplayName(watcherId)} does not mind or cannot look at {ResolveDisplayName(subjectId)} right now.";

        double knowsIn = noticing.KnowsIn(watcherId, subjectId, reason);
        string factors = reason.Each.Count == 0
            ? "plain"
            : string.Join(", ", reason.Each.Select(i => string.Create(CultureInfo.InvariantCulture, $"{i.Name}×{i.Factor:0.##}")));
        string timing = double.IsFinite(knowsIn)
            ? string.Create(CultureInfo.InvariantCulture, $"knows in {knowsIn:F1}s")
            : "never at this rate";
        return string.Create(CultureInfo.InvariantCulture,
            $"{ResolveDisplayName(watcherId)} -> {ResolveDisplayName(subjectId)}: {reason.How} {reason.Metres:F1}m, comes={reason.Comes:F2}/s enough={reason.Enough:F2} ({timing}) [{factors}]");
    }

    internal string FollowHappening(long happeningId)
    {
        IReadOnlyList<string> lines = KnowledgeWords.TellFollowed(knowledge, happeningId, clockSeconds());
        return lines.Count == 0
            ? $"No one currently remembers happening #{happeningId}."
            : string.Join("\n", lines);
    }

    internal static string FormatFollowCommand(WanderingNoticingModule? noticing, string happeningId)
    {
        if (noticing is null) return "no active world";
        if (!long.TryParse(happeningId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) || id <= 0)
            return $"invalid happening id '{happeningId}'";
        return noticing.FollowHappening(id);
    }

    internal static string FormatSoundCommand(WanderingNoticingModule? noticing, Vector3 localPos, Vector3 worldPos, string metres, string label)
    {
        if (noticing is null) return "no active world";
        if (!float.TryParse(metres, NumberStyles.Float, CultureInfo.InvariantCulture, out float carry) || !float.IsFinite(carry) || carry <= 0f)
            return $"invalid carry distance '{metres}'";
        long id = noticing.EmitTestSound(localPos, worldPos, carry, label);
        return string.Create(CultureInfo.InvariantCulture, $"emitted '{label}' ({carry:F1}m) as happening #{id}; {noticing.ReadoutStatus()}");
    }

    internal string ReadoutTraces()
    {
        double now = clockSeconds();
        foundTraces.Clear();
        traces.Find(now, foundTraces);
        if (foundTraces.Count == 0) return "No active traces.";
        return string.Join("\n", foundTraces.Select(entry => string.Create(CultureInfo.InvariantCulture,
            $"#{entry.Trace.Number} {entry.Trace.What} left={entry.Left * 100f:F0}% at=({entry.Trace.Where.Feet.X:F1},{entry.Trace.Where.Feet.Y:F1},{entry.Trace.Where.Feet.Z:F1}) on={entry.Trace.On ?? "-"}")));
    }

    /// <summary>Formats concise sensing + knowledge lines for one town resident in <c>craft.people.inspect</c>.</summary>
    internal string InspectPersonLines(PersonId personId)
    {
        string holderId = WanderingNoticingIds.PersonHolderId(personId);
        RustyWorlds.Noticing.Noticing noticing = EnsureBound();
        List<string> parts = [];
        foreach (Aware aware in noticing.Of(holderId))
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture,
                $"{ResolveDisplayName(aware.Of)}:{aware.How}({aware.Share * 100f:F0}%)"));
        }

        IReadOnlyList<string> known = KnowledgeWords.Tell(knowledge, holderId, clockSeconds());
        string sensing = parts.Count == 0 ? "calm" : string.Join(", ", parts);
        string memory = known.Count == 0 ? "none" : string.Join(" | ", known.Take(3));
        return $"noticing=[{sensing}] knows=[{memory}]";
    }

    // ---- INoticingRules implementation ----

    public ReadOnlyMemory<LightDescriptor> Lights => ReadOnlyMemory<LightDescriptor>.Empty;

    public void Watchers(List<Watcher> watchers)
    {
        foreach (NoticingCreatureEntry creature in creaturesById.Values)
        {
            watchers.Add(new Watcher(WanderingNoticingIds.CreatureId(creature.CreatureId), new Gaze(creature.LocalEye, NormalizeOrForward(creature.Forward)))
            {
                Looks = creature.Looks && !creature.IsFogFoe,
                Keen = creature.Keen,
            });
        }

        foreach (NoticingWildlifeEntry animal in wildlifeById.Values)
        {
            Vector3 eye = animal.LocalFeet + (Vector3.UnitY * MathF.Max(0.4f, animal.Body.Height * WanderingNoticingIds.WildlifeEyeHeightShare));
            watchers.Add(new Watcher(WanderingNoticingIds.WildlifeId(animal.HerdKey, animal.Number), new Gaze(eye, NormalizeOrForward(animal.Forward)))
            {
                Looks = true,
                Keen = animal.IsAlert,
            });
        }

        foreach (NoticingPersonEntry person in peopleById.Values)
        {
            if (person.Down) continue;
            Vector3 eye = person.LocalFeet + (Vector3.UnitY * WanderingNoticingIds.TownspersonEyeHeightMetres);
            watchers.Add(new Watcher(WanderingNoticingIds.PersonHolderId(person.PersonId), new Gaze(eye, NormalizeOrForward(person.Forward)))
            {
                Looks = !person.Indoors,
                Keen = person.IsAfraid || person.IsKeeper,
            });
        }
    }

    public void Subjects(List<Subject> subjects)
    {
        if (!currentPlayer.Hidden)
        {
            float height = currentPlayer.Crouched ? CrouchHeightMetres : PlayerHeightMetres;
            Thing playerThing = new(WanderingNoticingIds.PlayerId, ThingKind.Someone, currentPlayer.LocalFeet, new BodySize(PlayerRadiusMetres, height))
            {
                Name = "the player",
                Place = currentPlayer.Place,
            };
            subjects.Add(new Subject(playerThing)
            {
                Speed = currentPlayer.SpeedMetresPerSecond,
                Crouched = currentPlayer.Crouched,
                Light = Math.Clamp(currentPlayer.Light, 0.05f, 1f),
                Against = isOverworld() ? Backdrop.Bare : Backdrop.Much,
            });
        }

        // Cave & ruin creatures that take sides can notice each other (preserving free cave ecology).
        float ambientLight = isNight() ? WanderingNoticingIds.NightAmbientLight : WanderingNoticingIds.DefaultPlayerStandingLight;
        foreach (NoticingCreatureEntry creature in creaturesById.Values)
        {
            if (!creature.TakesSides || creature.IsResting) continue;
            Thing thing = new(WanderingNoticingIds.CreatureId(creature.CreatureId), ThingKind.Someone, creature.LocalFeet, creature.Body)
            {
                Name = $"{creature.KindId} #{creature.CreatureId}",
                Place = creature.Place,
                Hostile = true,
            };
            subjects.Add(new Subject(thing)
            {
                Speed = creature.Keen ? 3.5f : 0.8f,
                Light = ambientLight,
                Against = Backdrop.Much,
            });
        }

        // Missing-goods and fresh traces that keepers / hunters can come upon.
        foreach ((string subjectId, Trace trace) in activeTracesBySubject)
        {
            if (!string.Equals(trace.What, WanderingNoticingIds.TraceMissingGoods, StringComparison.Ordinal)) continue;
            Vector3 local = worldToLocal(trace.Where.Feet);
            Thing thing = new(subjectId, ThingKind.Something, local, new BodySize(TraceRadiusMetres, TraceHeightMetres))
            {
                Name = trace.What,
                Place = trace.Where.Place,
            };
            subjects.Add(new Subject(thing)
            {
                Light = ambientLight,
                Against = Backdrop.Much,
            });
        }
    }

    public float Lit(in Subject subject, float luminance) =>
        Math.Clamp(MathF.Max(subject.Light, Influencing.Lit(luminance)), 0.05f, 1f);

    public bool Minds(in Watcher watcher, in Subject subject)
    {
        if (string.Equals(watcher.Id, subject.Thing.Id, StringComparison.Ordinal)) return false;

        // 1. Creature watchers: mind the player, and hostile cave-vs-ruin creatures mind each other freely!
        if (creaturesById.TryGetValue(watcher.Id, out NoticingCreatureEntry creature))
        {
            if (string.Equals(subject.Thing.Id, WanderingNoticingIds.PlayerId, StringComparison.Ordinal))
                return !currentPlayer.Hidden;

            if (creature.TakesSides && creaturesById.TryGetValue(subject.Thing.Id, out NoticingCreatureEntry other) && other.TakesSides)
            {
                return sideAttitude is not null && sideAttitude(creature.ActorId, other.ActorId) == Attitude.Hostile;
            }

            return false;
        }

        // 2. Grazing wildlife watchers: mind the player ONLY (never prey on / get hunted by other grazing wildlife!).
        if (wildlifeById.ContainsKey(watcher.Id))
        {
            return string.Equals(subject.Thing.Id, WanderingNoticingIds.PlayerId, StringComparison.Ordinal) && !currentPlayer.Hidden;
        }

        // 3. Town residents: mind missing-goods traces at counters, and mind the player during commotion/afraid or keepers watching their counter.
        if (peopleById.TryGetValue(watcher.Id, out NoticingPersonEntry person))
        {
            if (WanderingNoticingIds.IsTraceSubject(subject.Thing.Id))
                return person.IsKeeper;

            if (string.Equals(subject.Thing.Id, WanderingNoticingIds.PlayerId, StringComparison.Ordinal))
                return person.IsAfraid || pendingTownActWatch || (person.IsKeeper && Vector3.Distance(watcher.From.Eyes, subject.Thing.Middle) <= 12f);
        }

        return false;
    }

    public void Sees(in Watcher watcher, in Subject subject, float metres, Influences influences)
    {
        if (peopleById.ContainsKey(watcher.Id))
        {
            // Townspeople use Worlds' full human sight model (straight ahead, corner of eye, blind behind).
            Influencing.Sight(in watcher, in subject, metres, influences);
        }
        else
        {
            // Wild creatures and grazing wildlife have wide-set eyes / swiveling ears: directional bias without a 0-blindspot
            // behind (except rooted fixtures which sense all round), while solid cover, smoke, and weather still block sight cleanly.
            bool isRooted = creaturesById.TryGetValue(watcher.Id, out NoticingCreatureEntry maybeRooted) && maybeRooted.IsRooted;
            if (!isRooted)
                AddAnimalFacing(in watcher, in subject, influences);
            Influencing.Distance(metres, influences);
            Influencing.Size(in subject, influences);
            Influencing.Moving(in subject, influences);
            Influencing.Open(in watcher, in subject, influences);
            influences.Add("dark", subject.Light);
        }

        if (influences.All <= 0f) return;

        // Weather rain / snow / fog hiding from Engine WeatherAir (#13112).
        WeatherAir air = weatherAir();
        if (isOverworld())
            WanderingNoticingIds.WeatherRules.See(in air, metres, influences);

        // Black-powder smoke (outdoors) & indoor smoke cover (S-smoke-cover, #12436, #13112 R13112-4, R13112-5):
        // dense smoke below PowderSmokeRules.SightHiddenBelow (0.18) blocks sight outright on geometry-clear rays.
        if (smokeVisibility is not null)
        {
            Thing thing = subject.Thing;
            float smoke = EvaluateSmokeVisibility(watcher.From.Eyes, in thing);
            if (smokeHidesTarget(smoke))
                influences.Add(WanderingNoticingIds.InfluenceSmoke, 0f);
            else if (smoke < 0.99f)
                influences.Add(WanderingNoticingIds.InfluenceSmoke, smoke);
        }

        if (creaturesById.TryGetValue(watcher.Id, out NoticingCreatureEntry creature))
        {
            // Whole mender door seals block sight cleanly.
            if (doorSealedBetween is not null && doorSealedBetween(creature.CreatureId, localToWorld(subject.Thing.Feet)))
            {
                influences.Add(WanderingNoticingIds.InfluenceSealed, 0f);
                return;
            }

            float maxRange = creature.IsResting && creature.WakeRange > 0f
                ? MathF.Min(creature.WakeRange, creature.SightRange)
                : creature.SightRange;
            if (isNight())
            {
                maxRange *= WanderingNoticingIds.HostileNightSightFactor;
                influences.Add(WanderingNoticingIds.InfluenceNightSight, WanderingNoticingIds.HostileNightSightFactor);
            }

            // Resting draft-hound downwind reduction (#10878).
            if (creature.IsResting && creature.Upwind is Vector2 upwind && creature.DownwindShare > 0f && creature.DownwindShare < 1f)
            {
                Vector3 targetWorld = localToWorld(subject.Thing.Feet);
                double share = DownwindWakeShare(
                    new Vector2(creature.WorldFeet.X, creature.WorldFeet.Z),
                    new Vector2(targetWorld.X, targetWorld.Z),
                    upwind,
                    creature.DownwindShare);
                if (share < 0.99d)
                {
                    maxRange *= (float)share;
                    influences.Add(WanderingNoticingIds.InfluenceDownwind, (float)share);
                }
            }

            // Channel sifter spore mark draws ruin hunters strongly (#10971).
            if (string.Equals(subject.Thing.Id, WanderingNoticingIds.PlayerId, StringComparison.Ordinal) && currentPlayer.SporeMarked)
                influences.Add(WanderingNoticingIds.InfluenceSpores, WanderingNoticingIds.SporeMarkSightFactor);
            else if (metres > maxRange)
                influences.Add(WanderingNoticingIds.InfluenceRangeCap, 0f);
        }
        else if (wildlifeById.TryGetValue(watcher.Id, out NoticingWildlifeEntry animal))
        {
            if (metres > animal.NoticeMetres)
                influences.Add(WanderingNoticingIds.InfluenceRangeCap, 0f);
        }
    }

    public void Hears(in Watcher watcher, in Sound sound, float metres, Influences influences)
    {
        WeatherAir air = weatherAir();
        if (isOverworld())
            WanderingNoticingIds.WeatherRules.Hear(in air, influences);

        if (creaturesById.TryGetValue(watcher.Id, out NoticingCreatureEntry creature))
        {
            if (creature.IsFogFoe)
            {
                influences.Add(WanderingNoticingIds.InfluenceMistEar, WanderingNoticingIds.FogFoeMistHearingFactor);
                return;
            }

            if (creature.IsResting)
            {
                influences.Add(WanderingNoticingIds.InfluenceResting, WanderingNoticingIds.RestingHearingFactor);
                if (creature.Upwind is Vector2 upwind && creature.DownwindShare > 0f && creature.DownwindShare < 1f)
                {
                    Vector3 soundWorld = localToWorld(sound.Where);
                    double share = DownwindWakeShare(
                        new Vector2(creature.WorldFeet.X, creature.WorldFeet.Z),
                        new Vector2(soundWorld.X, soundWorld.Z),
                        upwind,
                        creature.DownwindShare);
                    if (share < 0.99d)
                        influences.Add(WanderingNoticingIds.InfluenceDownwind, (float)share);
                }
            }
        }
        else if (peopleById.TryGetValue(watcher.Id, out NoticingPersonEntry person) && person.Indoors)
        {
            influences.Add(WanderingNoticingIds.InfluenceIndoors, WanderingNoticingIds.IndoorsHearingFactor);
        }
    }

    public Account Knows(in Watcher watcher, in Subject subject, double at)
    {
        if (activeTracesBySubject.TryGetValue(subject.Thing.Id, out Trace? trace))
        {
            return new Account($"trace:{trace.Number}", trace.What)
            {
                Happening = trace.Happening,
                At = trace.At,
                Where = trace.Where,
                Within = 2f,
                Sure = Sure.Certain,
            };
        }

        Thing thing = subject.Thing;
        Spot? spot = SpotOf(in thing);
        return new Account($"seen:{subject.Thing.Id}", WanderingNoticingIds.AccountSeen)
        {
            Who = subject.Thing.Id,
            At = at,
            Where = spot,
            Within = 2f,
            Sure = Sure.Certain,
        };
    }

    public Account Saw(in Watcher watcher, in Subject subject, Account act, bool known) =>
        known || Vector3.Distance(watcher.From.Eyes, subject.Thing.Middle) <= 20f
            ? act
            : act with { By = null, Sure = Sure.Fairly };

    public Spot? SpotOf(in Thing thing) =>
        new(string.IsNullOrEmpty(thing.Place) ? CurrentPlaceName() : thing.Place, localToWorld(thing.Feet));

    /// <summary>
    /// Wandering's streaming voxel overworld and caves resolve wall/shut-door sound attenuation synchronously through
    /// <see cref="Barriers.Heard"/> rather than blocking the simulation thread on <c>Barriers.Await</c> acoustic air bakes.
    /// </summary>
    public float? Round(Vector3 from, Vector3 to, float within) => float.PositiveInfinity;

    public Taking By(string watcher)
    {
        if (creaturesById.TryGetValue(watcher, out NoticingCreatureEntry creature))
            return creature.IsPuzzle ? WanderingNoticingIds.PuzzleCreatureTaking : WanderingNoticingIds.HostileCreatureTaking;
        if (wildlifeById.ContainsKey(watcher))
            return WanderingNoticingIds.WildlifeTaking;
        return WanderingNoticingIds.TownspersonTaking;
    }

    // ---- Internal helpers ----

    private void EmitSound(
        in Sound sound,
        Vector3 worldPos,
        double now,
        bool alertCreatures,
        bool startleWildlife,
        bool frightenTown,
        HashSet<string>? alreadyReacted = null,
        float? townCapOverride = null)
    {
        RustyWorlds.Noticing.Noticing noticing = EnsureBound();
        float townCap = townCapOverride ?? (string.Equals(sound.Says.What, WanderingNoticingIds.AccountBlast, StringComparison.Ordinal)
            ? WanderingNoticingIds.TownCloseBlastMetres
            : WanderingNoticingIds.TownCloseGunshotMetres);
        HashSet<string> reacted = alreadyReacted is not null
            ? new HashSet<string>(alreadyReacted, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        long happening = sound.Says.Happening ?? 0L;
        SoundReactionPolicy policy = new(
            happening,
            worldPos,
            sound.Says.What,
            alertCreatures,
            startleWildlife,
            frightenTown,
            townCap,
            reacted);
        if (happening > 0L)
        {
            pendingSoundPolicies[happening] = policy;
            PrunePendingPolicies();
        }

        // Route sound exclusively through shared Noticing.Sounds (which applies Hears weather, resting,
        // downwind directional reduction, indoors, and Barriers.Heard) and derive all reactions strictly
        // from shared hearing results (#13112 R13112-2).
        int changesBefore = noticing.Changes.Count;
        noticing.Sounds(in sound, now);
        soundsEmitted++;

        IReadOnlyList<Change> changes = noticing.Changes;
        for (int i = changesBefore; i < changes.Count; i++)
        {
            Change change = changes[i];
            Aware? aware = noticing.Of(change.Watcher, change.Of);
            if (aware?.Why?.How != How.Heard) continue;
            ApplySoundReaction(change.Watcher, policy, aware, isDawnLearned: false);
        }
    }

    private void ProcessShowWitnessChanges(
        RustyWorlds.Noticing.Noticing noticing,
        int changesBefore,
        bool frightenTown,
        HashSet<string> witnessedWatchers)
    {
        IReadOnlyList<Change> changes = noticing.Changes;
        for (int i = changesBefore; i < changes.Count; i++)
        {
            Change change = changes[i];
            bool saw = change.Learned?.How == How.Saw
                || noticing.Of(change.Watcher, change.Of)?.Why?.How == How.Saw;
            if (!saw) continue;
            ApplyShowWitnessReaction(change.Watcher, frightenTown, witnessedWatchers);
        }
    }

    private void ApplyShowWitnessReaction(string watcherId, bool frightenTown, HashSet<string> witnessedWatchers)
    {
        if (!WanderingNoticingIds.TryParsePersonId(watcherId, out string shortHex)) return;
        if (peopleById.TryGetValue(watcherId, out NoticingPersonEntry person) && (person.Down || person.Indoors)) return;
        if (!witnessedWatchers.Add(watcherId)) return;
        if (frightenTown)
            OnPersonFrightened?.Invoke(shortHex, How.Saw, true);
        witnessesNotified++;
    }

    private void ApplySoundReaction(string watcherId, SoundReactionPolicy policy, Aware? aware, bool isDawnLearned)
    {
        if (policy.AlertCreatures
            && OnCreatureAlerted is not null
            && WanderingNoticingIds.TryParseCreatureId(watcherId, out int creatureId))
        {
            if (creaturesById.TryGetValue(watcherId, out NoticingCreatureEntry creature) && creature.IsFogFoe) return;
            if (policy.ReactedWatchers.Add(watcherId))
                OnCreatureAlerted(creatureId, policy.WorldPos, policy.What);
            return;
        }

        if (policy.StartleWildlife
            && OnWildlifeStartled is not null
            && WanderingNoticingIds.TryParseWildlifeId(watcherId, out string herdKey, out int number))
        {
            // Domain rule: only startle grazing herds on sounds loud enough to cross Enough (knows/dawns).
            bool loudEnough = isDawnLearned || (aware is not null && aware.Sum >= aware.Enough - AwareEnoughTolerance);
            if (loudEnough && policy.ReactedWatchers.Add(watcherId))
                OnWildlifeStartled(herdKey, number, policy.WorldPos);
            return;
        }

        if (policy.FrightenTown
            && OnPersonFrightened is not null
            && WanderingNoticingIds.TryParsePersonId(watcherId, out string shortHex))
        {
            if (!peopleById.TryGetValue(watcherId, out NoticingPersonEntry person) || person.Down || person.Indoors) return;
            if (Vector3.Distance(person.WorldFeet, policy.WorldPos) > policy.TownCapMetres) return;
            if (policy.ReactedWatchers.Add(watcherId))
            {
                OnPersonFrightened(shortHex, How.Heard, false);
                witnessesNotified++;
            }
        }
    }

    private void DispatchChanges(IReadOnlyList<Change> changes)
    {
        if (changes.Count == 0) return;
        RustyWorlds.Noticing.Noticing noticing = EnsureBound();
        for (int i = 0; i < changes.Count; i++)
        {
            Change change = changes[i];

            // Suspicion (Unaware -> Uneasy) drives hunter investigation through shared Noticing (#13112 R13112-1).
            if (change.Is == Awareness.Uneasy
                && change.Was == Awareness.Unaware
                && string.Equals(change.Of, WanderingNoticingIds.PlayerId, StringComparison.Ordinal)
                && WanderingNoticingIds.TryParseCreatureId(change.Watcher, out int suspectId)
                && OnCreatureSuspicious is not null)
            {
                Aware? aware = noticing.Of(change.Watcher, change.Of);
                Vector3 spotWorld = aware is not null ? localToWorld(aware.Where) : currentPlayer.WorldFeet;
                string why = aware?.Why?.How == How.Heard ? "sound" : "sight";
                OnCreatureSuspicious(suspectId, spotWorld, why);
                unsaved = true;
            }

            if (change.Is == Awareness.Knows)
                unsaved = true;

            if (change.Learned is not Learned learned) continue;
            unsaved = true;

            long happening = learned.Account.Happening ?? 0;
            if (learned.How == How.Saw && happening > 0 && pendingShowPolicies.TryGetValue(happening, out ShowWitnessPolicy? showPolicy))
            {
                ApplyShowWitnessReaction(change.Watcher, showPolicy.FrightenTown, showPolicy.WitnessedWatchers);
                continue;
            }

            if (learned.How == How.Heard)
            {
                if (happening > 0 && pendingSoundPolicies.TryGetValue(happening, out SoundReactionPolicy? soundPolicy))
                {
                    ApplySoundReaction(change.Watcher, soundPolicy, noticing.Of(change.Watcher, change.Of), isDawnLearned: true);
                }
                else if (WanderingNoticingIds.TryParseCreatureId(change.Watcher, out int creatureId)
                    && learned.Account.Where is Spot spot)
                {
                    OnCreatureAlerted?.Invoke(creatureId, spot.Feet, learned.Account.What);
                }
            }
        }
    }

    private void PrunePendingPolicies()
    {
        if (pendingSoundPolicies.Count > MaxTrackedEventPolicies)
        {
            long oldest = pendingSoundPolicies.Keys.Min();
            pendingSoundPolicies.Remove(oldest);
        }

        if (pendingShowPolicies.Count > MaxTrackedEventPolicies)
        {
            long oldest = pendingShowPolicies.Keys.Min();
            pendingShowPolicies.Remove(oldest);
        }
    }

    private float EvaluateSmokeVisibility(Vector3 eye, in Thing thing)
    {
        Vector3 middle = thing.Middle;
        Vector3 top = thing.Feet + (Vector3.UnitY * (thing.Body.Height * SubjectTopHeightShare));
        float radius = thing.Body.Radius;
        Barriers liveBarriers = barriers.Current;
        bool midClear = LineReaches(liveBarriers, eye, middle, radius);
        bool topClear = LineReaches(liveBarriers, eye, top, radius);
        if (!midClear && !topClear) return 0f;

        float best = 0f;
        if (midClear)
            best = MathF.Max(best, Math.Clamp(smokeVisibility!(eye, middle), 0f, 1f));
        if (topClear)
            best = MathF.Max(best, Math.Clamp(smokeVisibility!(eye, top), 0f, 1f));
        return best;
    }

    private static bool LineReaches(Barriers liveBarriers, Vector3 eyes, Vector3 point, float radius)
    {
        Vector3 way = point - eyes;
        float length = way.Length();
        float far = length - radius;
        return far <= 0f || liveBarriers.Clear(Reaching.Look, eyes, eyes + (way * (far / length))) >= far - GeometryReachToleranceMetres;
    }

    private static void AddAnimalFacing(in Watcher watcher, in Subject subject, Influences into)
    {
        Vector3 way = (subject.Thing.Middle - watcher.From.Eyes) with { Y = 0f };
        Vector3 ahead = watcher.From.Forward with { Y = 0f };
        float lengths = way.Length() * ahead.Length();
        if (lengths < 1e-4f) return;
        float cosine = Vector3.Dot(way, ahead) / lengths;
        if (cosine < WanderingNoticingIds.AnimalBesideCosine)
            into.Add(WanderingNoticingIds.InfluenceRearFacing, WanderingNoticingIds.AnimalRearFacingFactor);
        else if (cosine < WanderingNoticingIds.AnimalAheadCosine)
            into.Add(WanderingNoticingIds.InfluenceSideFacing, WanderingNoticingIds.AnimalSideFacingFactor);
    }

    private void RefreshWorldEntities()
    {
        currentPlayer = ReadPlayer?.Invoke() ?? new NoticingPlayerSnapshot(
            CurrentPlaceName(),
            Vector3.Zero,
            Vector3.Zero,
            0f,
            false,
            WanderingNoticingIds.DefaultPlayerStandingLight,
            false,
            false,
            Hidden: true);

        creaturesById.Clear();
        if (GatherCreatures is not null)
        {
            List<NoticingCreatureEntry> list = [];
            GatherCreatures(list);
            for (int i = 0; i < list.Count; i++)
            {
                NoticingCreatureEntry entry = list[i];
                string id = WanderingNoticingIds.CreatureId(entry.CreatureId);
                creaturesById[id] = entry;
                displayNames[id] = $"{entry.KindId} #{entry.CreatureId}";
            }
        }

        wildlifeById.Clear();
        if (GatherWildlife is not null)
        {
            List<NoticingWildlifeEntry> list = [];
            GatherWildlife(list);
            for (int i = 0; i < list.Count; i++)
            {
                NoticingWildlifeEntry entry = list[i];
                string id = WanderingNoticingIds.WildlifeId(entry.HerdKey, entry.Number);
                wildlifeById[id] = entry;
                displayNames[id] = $"{entry.KindId} #{entry.Number}";
            }
        }

        peopleById.Clear();
        if (GatherPeople is not null)
        {
            List<NoticingPersonEntry> list = [];
            GatherPeople(list);
            for (int i = 0; i < list.Count; i++)
            {
                NoticingPersonEntry entry = list[i];
                string id = WanderingNoticingIds.PersonHolderId(entry.PersonId);
                peopleById[id] = entry;
                displayNames[id] = entry.FullName;
            }
        }

        activeTracesBySubject.Clear();
        foundTraces.Clear();
        traces.Find(clockSeconds(), foundTraces);
        for (int i = 0; i < foundTraces.Count; i++)
        {
            Trace t = foundTraces[i].Trace;
            activeTracesBySubject[WanderingNoticingIds.TraceSubjectId(t.Number)] = t;
        }
    }

    private RustyWorlds.Noticing.Noticing EnsureBound()
    {
        Barriers live = barriers.Current;
        if (liveNoticing is null || !ReferenceEquals(live, boundBarriers))
        {
            IReadOnlyList<Noticer>? carried = liveNoticing?.Read();
            boundBarriers = live;
            liveNoticing = new RustyWorlds.Noticing.Noticing(this, live, knowledge);
            if (carried is { Count: > 0 })
                liveNoticing.Restore(carried);
            liveOverlay = new NoticingOverlay(liveNoticing, ResolveDisplayName, WanderingNoticingIds.OverlayReachMetres);
        }

        return liveNoticing;
    }

    private NoticingOverlay EnsureOverlay()
    {
        EnsureBound();
        return liveOverlay!;
    }

    private void OnFrameRebased(Vector3 offset)
    {
        if (!started || disposed || !isOverworld()) return;
        liveNoticing?.MoveOrigin(offset);
    }

    private float EvaluateTraceRemaining(Trace trace, double now)
    {
        double age = now - trace.At;
        if (age < 0d) return 1f;
        double maxLife = trace.What switch
        {
            WanderingNoticingIds.TraceShot => WanderingNoticingIds.ShotTraceLifetimeSeconds,
            WanderingNoticingIds.TraceBlast => WanderingNoticingIds.BlastTraceLifetimeSeconds,
            WanderingNoticingIds.TraceSpores => WanderingNoticingIds.SporeTraceLifetimeSeconds,
            WanderingNoticingIds.TraceTracks => WanderingNoticingIds.TracksTraceLifetimeSeconds,
            WanderingNoticingIds.TraceMissingGoods => WanderingNoticingIds.MissingGoodsTraceLifetimeSeconds,
            _ => WanderingNoticingIds.ShotTraceLifetimeSeconds,
        };

        // Rain washes outdoor tracks and powder residue away faster (docs/noticing.md).
        if (isOverworld() && trace.What is WanderingNoticingIds.TraceTracks or WanderingNoticingIds.TraceShot)
        {
            float rain = Math.Clamp(weatherAir().Rain, 0f, 30f);
            if (rain > 0.1f)
                maxLife /= 1d + (rain * 0.35d);
        }

        if (age >= maxLife) return 0f;
        return Math.Clamp((float)(1d - (age / maxLife)), 0f, 1f);
    }

    private string CurrentPlaceName() => isOverworld() ? WanderingNoticingIds.LandPlace : "space";

    /// <summary>Matches <c>HunterRules.WakeShare</c> for a resting hunter facing into its draft (#10878): full upwind, <paramref name="downwindShare"/> downwind.</summary>
    private static double DownwindWakeShare(Vector2 creature, Vector2 approach, Vector2 upwind, double downwindShare)
    {
        Vector2 toward = approach - creature;
        if (toward.LengthSquared() < 1e-6f || upwind.LengthSquared() < 1e-6f) return 1d;
        double cos = Math.Clamp(Vector2.Dot(Vector2.Normalize(toward), Vector2.Normalize(upwind)), -1d, 1d);
        return downwindShare + ((1d - downwindShare) * ((cos + 1d) / 2d));
    }

    private string ResolveDisplayName(string id)
    {
        if (string.Equals(id, WanderingNoticingIds.PlayerId, StringComparison.Ordinal)) return "player";
        return displayNames.TryGetValue(id, out string? name) ? name : id;
    }

    private string ResolveHolderQuery(string query)
    {
        string trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Equals("player", StringComparison.OrdinalIgnoreCase))
            return WanderingNoticingIds.PlayerId;
        if (creaturesById.ContainsKey(trimmed) || wildlifeById.ContainsKey(trimmed) || peopleById.ContainsKey(trimmed))
            return trimmed;
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cid))
            return WanderingNoticingIds.CreatureId(cid);
        foreach ((string id, NoticingPersonEntry person) in peopleById)
        {
            if (person.PersonId.ShortHex.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)
                || person.FullName.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                return id;
        }

        foreach ((string id, NoticingCreatureEntry creature) in creaturesById)
        {
            if (creature.KindId.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                return id;
        }

        return trimmed;
    }

    private static Vector3 NormalizeOrForward(Vector3 v)
    {
        float lenSq = v.LengthSquared();
        return lenSq > 1e-6f ? v / MathF.Sqrt(lenSq) : -Vector3.UnitZ;
    }

    private sealed class DelegatingNoticingOverlay(WanderingNoticingModule owner) : IOverlay
    {
        public string Name => "noticing";
        public string Shows => "Watchers, gaze cones, suspicion gauges, and where each watcher thinks subjects are.";
        public void Draw(Drawing on)
        {
            if (!owner.started || owner.disposed) return;
            owner.EnsureOverlay().Draw(on);
        }
    }

    /// <summary>
    /// Shared <see cref="IUniformRules"/> for Wandering Years' frontier towns over <see cref="WanderingNoticingModule.Knowledge"/> (#13273):
    /// keeps <c>reached for</c> / <c>fumbled at</c> non-hostile, treats genuine <c>returned</c> deeds as <see cref="Attitude.Neutral"/>,
    /// and links neighbours/keepers of the same settlement community cleanly.
    /// </summary>
    private sealed class WanderingTownUniformRules(
        Dictionary<string, string> holderSides,
        Dictionary<string, string> sideNames) : IUniformRules
    {
        private const string BeganDeed = "reached for";
        private const string InterruptedDeed = "fumbled at";
        private const string ReturnedDeed = "returned";

        public UniformPiece? PieceOf(in Lot lot) => null;
        public IReadOnlyList<Worn> WornBy(string subject) => [];
        public string? TrueSideOf(string subject) => holderSides.GetValueOrDefault(subject);

        public Attitude Between(string side, string other)
        {
            if (string.Equals(side, other, StringComparison.Ordinal)) return Attitude.Friendly;
            string leftTown = TownPrefixOf(side);
            string rightTown = TownPrefixOf(other);
            return leftTown.Length > 0 && string.Equals(leftTown, rightTown, StringComparison.Ordinal)
                ? Attitude.Friendly
                : Attitude.Neutral;
        }

        public string SideName(string side)
        {
            if (sideNames.TryGetValue(side, out string? named)) return named;
            int slash = side.LastIndexOf('/');
            return slash >= 0 && slash + 1 < side.Length ? side[(slash + 1)..] : side;
        }

        public Attitude? AgainstDeed(string watcher, string? watcherSide, string victimSide, ReadOnlySpan<char> deed)
        {
            if (deed.SequenceEqual(ReturnedDeed)) return Attitude.Neutral;
            if (deed.SequenceEqual(BeganDeed) || deed.SequenceEqual(InterruptedDeed)) return null;
            if (watcherSide is null) return null;
            return string.Equals(watcherSide, victimSide, StringComparison.Ordinal)
                || Between(watcherSide, victimSide) == Attitude.Friendly
                ? Attitude.Hostile
                : null;
        }

        private static string TownPrefixOf(string side)
        {
            if (string.IsNullOrEmpty(side)) return string.Empty;
            string normalized = NormalizeSideId(side);
            if (normalized.StartsWith("town/", StringComparison.Ordinal))
            {
                int secondSlash = normalized.IndexOf('/', 5);
                return secondSlash > 5 ? normalized[..secondSlash] : normalized;
            }
            int slash = normalized.IndexOf('/');
            return slash > 0 ? normalized[..slash] : normalized;
        }
    }
}
