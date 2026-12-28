using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Chemistry;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>
/// Owns black-powder smoke, muzzle flashes, sparks, flash point lights, charge smoke, indoor-vs-outdoor smoke routing,
/// sight-blocking queries (<c>engine.PowderSmoke.ReadAlong</c> + <see cref="IndoorSmokeModule.VisibilityThroughSmoke"/>),
/// <see cref="WorldFrame.Rebased"/> shifting, overworld fog-stirring wakes, and save/restore persistence (#12436).
/// </summary>
internal sealed class PowderSmokeModule : IProductModule, IDisposable
{
    private const double CloudSyncIntervalSeconds = 1.0;
    private const double AutoSaveIntervalSeconds = 5.0;
    private const float SightProbeMetres = 10f;
    private const float AdsRightScale = 0.22f;
    private const float AdsDownScale = 0.35f;
    private const float PanForwardScale = 0.42f;
    private const float PanRightOffset = 0.04f;
    private const float PanUpBias = 1.0f;
    private const float PanSideBias = 0.35f;
    private const float VolleyDistanceMetres = 10f;
    private const float VolleySpacingMetres = 1.15f;
    private const float VolleyEyeHeightMetres = 1.45f;
    private const int MinVolleyCount = 1;
    private const int MaxVolleyCount = 64;
    private const float DefaultChargeDistanceMetres = 6f;

    private static readonly Vector3 FlashColour = new(
        PowderSmokeRules.FlashColorR,
        PowderSmokeRules.FlashColorG,
        PowderSmokeRules.FlashColorB);

    private struct FlashSlot
    {
        internal Vector3 At;
        internal float Strength;
        internal float Reach;
        internal float Duration;
        internal float Left;
    }

    private sealed class PendingBarrelShot
    {
        internal required PowderWeaponSpec Spec { get; init; }
        internal Vector3 MuzzleLocal;
        internal Vector3 Direction;
        internal Vector3 Right;
        internal float GroundYLocal;
        internal required bool IsOverworld { get; init; }
        internal required bool IsUnderground { get; init; }
        internal SpatialSession? IndoorSession { get; init; }
        internal double VoxelSize { get; init; }
        internal (Vector3 Min, Vector3 Max)? Bounds { get; init; }
        internal bool WithLight { get; init; }
        internal float RemainingSeconds;
    }

    private readonly IEngineContext engine;
    private readonly WorldFrame frame;
    private readonly IndoorSmokeModule? indoorSmoke;
    private readonly Func<ActiveSmokeSpace> activeSpace;
    private readonly Func<Vector3> playerEyeWorld;
    private readonly Func<Vector3> playerFeetWorld;
    private readonly Func<Vector3> playerForward;
    private readonly Func<float, float, float> groundHeightWorld;
    private readonly Func<IEnumerable<(int Key, Vector3 LocalPos)>>? outdoorMovers;
    private readonly ProductSaveSlot<IReadOnlyList<SavedPowderCloud>>? saveSlot;

    private readonly Light[] flashLights = new Light[ProductIds.PowderFlashLightLimit];
    private readonly FlashSlot[] flashes = new FlashSlot[ProductIds.PowderFlashLightLimit];
    private readonly List<PendingBarrelShot> pendingShots = [];
    private readonly List<PowderShot> outdoorBatch = [];
    private readonly MistStirrers outdoorStirrers;

    private int nextFlashLight;
    private ulong particleSeed = 0x504F_5744_4552UL;
    private bool lightsCreated;
    private bool started;
    private bool disposed;
    private bool hasOutdoorClouds;
    private bool lastSavedNonEmpty;
    private bool saveDirty;
    private double sinceCloudSync;
    private double sinceAutoSave;

    private double totalBurntGrams;
    private long outdoorShotCount;
    private long indoorPuffCount;
    private long chargeCount;
    private long sightBlockedCount;
    private int rebaseCount;

    internal PowderSmokeModule(
        IEngineContext engine,
        WorldFrame frame,
        ProductStore? store,
        SaveIdentity? saveIdentity,
        IndoorSmokeModule? indoorSmoke,
        Func<ActiveSmokeSpace> activeSpace,
        Func<Vector3> playerEyeWorld,
        Func<Vector3> playerFeetWorld,
        Func<Vector3> playerForward,
        Func<float, float, float> groundHeightWorld,
        Func<IEnumerable<(int Key, Vector3 LocalPos)>>? outdoorMovers = null)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.indoorSmoke = indoorSmoke;
        this.activeSpace = activeSpace ?? throw new ArgumentNullException(nameof(activeSpace));
        this.playerEyeWorld = playerEyeWorld ?? throw new ArgumentNullException(nameof(playerEyeWorld));
        this.playerFeetWorld = playerFeetWorld ?? throw new ArgumentNullException(nameof(playerFeetWorld));
        this.playerForward = playerForward ?? throw new ArgumentNullException(nameof(playerForward));
        this.groundHeightWorld = groundHeightWorld ?? throw new ArgumentNullException(nameof(groundHeightWorld));
        this.outdoorMovers = outdoorMovers;
        outdoorStirrers = new MistStirrers(engine);

        if (store is not null && saveIdentity is SaveIdentity id)
        {
            saveSlot = new ProductSaveSlot<IReadOnlyList<SavedPowderCloud>>(
                engine, store, SaveManifest.PowderSmoke, new PowderSmokeCodec(id));
        }

        this.frame.Rebased += OnRebased;
    }

    /// <summary>Total grams of black powder burnt across shots and charges this session.</summary>
    internal double TotalBurntGrams => totalBurntGrams;

    /// <summary>Number of outdoor shots/plumes submitted to <c>engine.PowderSmoke</c>.</summary>
    internal long OutdoorShotCount => outdoorShotCount;

    /// <summary>Number of indoor powder puffs routed into room-respecting <c>engine.Smoke</c>.</summary>
    internal long IndoorPuffCount => indoorPuffCount;

    /// <summary>Number of pending delayed flintlock barrel shots awaiting ignition.</summary>
    internal int PendingFlintlockCount => pendingShots.Count;

    /// <summary>Number of <see cref="WorldFrame.Rebased"/> origin shifts handled.</summary>
    internal int RebaseCount => rebaseCount;

    /// <summary>Number of outdoor clouds currently alive in <c>engine.PowderSmoke</c>.</summary>
    internal int ActiveOutdoorCloudCount => engine.PowderSmoke.Read().Length;

    public void Start()
    {
        if (started || disposed)
        {
            return;
        }

        started = true;

        // Pre-warm the GPU powder-smoke pass during load so the first shot never misses smoke (docs/powder-smoke.md).
        engine.PowderSmoke.SetPolicy(new PowderSmokePolicy(
            PowderSmokeRules.DefaultHidesPerGram,
            PowderSmokeRules.DefaultHalfLifeSeconds,
            PowderSmokeRules.DefaultMostClouds));
        engine.PowderSmoke.SetLook(default);

        CreateFlashLights();
        RestoreSavedClouds();
    }

    public void Update(ProductStep step)
    {
        if (disposed || !started)
        {
            return;
        }

        float dt = (float)Math.Clamp(step.ElapsedSeconds, 0d, 0.25d);
        StepPendingFlintlocks(dt);
        FlushOutdoorBatch();
        StepFlashLights(dt);

        sinceCloudSync += dt;
        if (hasOutdoorClouds && sinceCloudSync >= CloudSyncIntervalSeconds)
        {
            sinceCloudSync = 0d;
            int live = engine.PowderSmoke.Read().Length;
            if (live == 0)
            {
                hasOutdoorClouds = false;
                outdoorStirrers.Clear(ProductIds.PowderSmokeStirrerBase);
                if (lastSavedNonEmpty)
                {
                    saveDirty = true;
                }
            }
            else
            {
                saveDirty = true;
            }
        }

        // Stir outdoor black-powder smoke as the player and nearby bodies move through it (docs/powder-smoke.md).
        ActiveSmokeSpace space = activeSpace();
        if (hasOutdoorClouds && space.IsOverworld && !space.IsUnderground && dt > 0f)
        {
            List<(int Key, Vector3 At)> movers =
            [
                (MistStirrers.PlayerId, frame.ToLocal(playerFeetWorld()) + Vector3.UnitY),
            ];
            if (outdoorMovers is not null)
            {
                foreach ((int key, Vector3 pos) in outdoorMovers())
                {
                    movers.Add((key, pos));
                }
            }

            outdoorStirrers.Step(dt, movers, static _ => true, ProductIds.PowderSmokeStirrerBase);
        }
        else if (outdoorStirrers.Live > 0)
        {
            outdoorStirrers.Clear(ProductIds.PowderSmokeStirrerBase);
        }

        sinceAutoSave += dt;
        if (saveDirty && sinceAutoSave >= AutoSaveIntervalSeconds)
        {
            sinceAutoSave = 0d;
            FlushSave();
        }
    }

    public void Restart()
    {
        pendingShots.Clear();
        outdoorBatch.Clear();
        engine.PowderSmoke.Clear();
        hasOutdoorClouds = false;
        saveDirty = lastSavedNonEmpty;
        outdoorStirrers.Clear(ProductIds.PowderSmokeStirrerBase);
        ExtinguishFlashLights();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        if (started)
        {
            FlushSave();
        }

        disposed = true;
        frame.Rebased -= OnRebased;
        pendingShots.Clear();
        outdoorBatch.Clear();
        outdoorStirrers.Clear(ProductIds.PowderSmokeStirrerBase);
        if (lightsCreated)
        {
            for (int index = 0; index < flashLights.Length; index++)
            {
                flashLights[index]?.Dispose();
            }

            lightsCreated = false;
        }
    }

    /// <summary>Cancels any pending delayed flintlock barrel shots tied to a closing separate spatial session (#12436).</summary>
    internal void CancelSessionPendingShots(SpatialSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        pendingShots.RemoveAll(shot => ReferenceEquals(shot.IndoorSession, session));
    }

    /// <summary>Fires the player's currently equipped (or specified) black-powder firearm along the player's aim.</summary>
    internal bool FirePlayerWeapon(string weaponId, bool aimingDownSights)
    {
        if (!PowderWeaponSpecs.TryGet(weaponId, out PowderWeaponSpec spec))
        {
            return false;
        }

        ActiveSmokeSpace space = activeSpace();
        Vector3 eyeWorld = playerEyeWorld();
        Vector3 eyeLocal = space.IsOverworld ? frame.ToLocal(eyeWorld) : eyeWorld;
        Vector3 dir = NormalizeOrForward(playerForward());
        Vector3 right = RightOf(dir);
        float groundYLocal = space.IsOverworld
            ? groundHeightWorld(eyeWorld.X, eyeWorld.Z) - frame.Origin.Y
            : playerFeetWorld().Y;

        FireWeaponSpec(
            spec,
            eyeLocal,
            dir,
            right,
            aimingDownSights,
            space.IsOverworld,
            groundYLocal,
            space.Session,
            space.IsUnderground,
            space.VoxelSize,
            space.Bounds,
            withLight: true,
            flushImmediately: true);
        return true;
    }

    /// <summary>
    /// Unified firearm discharge entry point for player, NPCs, hunters, volleys, and debug commands (#12436).
    /// Automatically handles flintlock pan + delayed barrel ignition, scatter plumes, muzzle flash/sparks/lamp,
    /// and indoor (<c>engine.Smoke</c>) vs outdoor (<c>engine.PowderSmoke</c>) routing.
    /// </summary>
    internal bool FireWeapon(
        string weaponId,
        Vector3 shooterEyeLocal,
        Vector3 aimDirection,
        bool aimingDownSights,
        bool isOverworld,
        float groundYLocal,
        SpatialSession? indoorSession = null,
        bool isUnderground = false,
        double voxelSize = TerrainConstants.VoxelSize,
        (Vector3 Min, Vector3 Max)? bounds = null,
        bool withLight = true,
        bool flushImmediately = true)
    {
        if (!PowderWeaponSpecs.TryGet(weaponId, out PowderWeaponSpec spec))
        {
            return false;
        }

        Vector3 dir = NormalizeOrForward(aimDirection);
        Vector3 right = RightOf(dir);
        FireWeaponSpec(
            spec,
            shooterEyeLocal,
            dir,
            right,
            aimingDownSights,
            isOverworld,
            groundYLocal,
            indoorSession,
            isUnderground,
            voxelSize,
            bounds,
            withLight,
            flushImmediately);
        return true;
    }

    /// <summary>Detonates a blasting powder charge in the overworld (routing indoors to <c>engine.Smoke</c> when roofed).</summary>
    internal void FireOverworldCharge(Vector3 localPos, float radiusMetres)
    {
        ActiveSmokeSpace space = activeSpace();
        Vector3 world = frame.ToWorld(localPos);
        float groundYLocal = groundHeightWorld(world.X, world.Z) - frame.Origin.Y;
        FireCharge(
            localPos,
            radiusMetres,
            isOverworld: space.IsOverworld,
            groundYLocal,
            indoorSession: space.Session,
            isUnderground: space.IsUnderground,
            voxelSize: space.VoxelSize,
            bounds: space.Bounds);
    }

    /// <summary>Detonates a blasting powder charge inside a separate cave or dungeon session (always routed to <c>engine.Smoke</c>).</summary>
    internal void FireSeparateSpaceCharge(
        SpatialSession session,
        Vector3 sessionPos,
        float radiusMetres,
        double voxelSize,
        (Vector3 Min, Vector3 Max)? bounds)
    {
        FireCharge(
            sessionPos,
            radiusMetres,
            isOverworld: false,
            groundYLocal: sessionPos.Y,
            indoorSession: session,
            isUnderground: true,
            voxelSize: voxelSize,
            bounds: bounds);
    }

    /// <summary>
    /// Detonates a black-powder charge at <paramref name="localPos"/>: emits volumetric open-air
    /// <c>engine.PowderSmoke</c> with <see cref="Vector3.Zero"/> direction (or room-respecting <c>engine.Smoke</c>
    /// indoors), plus incandescent GPU flash, sparks, and a bright flash point light.
    /// </summary>
    internal void FireCharge(
        Vector3 localPos,
        float radiusMetres,
        bool isOverworld,
        float groundYLocal,
        SpatialSession? indoorSession = null,
        bool isUnderground = false,
        double voxelSize = TerrainConstants.VoxelSize,
        (Vector3 Min, Vector3 Max)? bounds = null)
    {
        float grams = PowderSmokeRules.ChargeGramsForRadius(radiusMetres);
        float flashSize = PowderSmokeRules.ChargeFlashSizeForRadius(radiusMetres);
        float height = MathF.Max(localPos.Y - groundYLocal, 0.1f);
        chargeCount++;
        totalBurntGrams += grams;

        bool routedIndoors = TryPuffIndoors(
            localPos,
            new Vector3(Math.Clamp(radiusMetres * 0.45f, 0.5f, 1.8f)),
            grams,
            PowderSmokeRules.IndoorHeatJoules(grams),
            isOverworld,
            isUnderground,
            indoorSession,
            voxelSize,
            bounds);

        if (!routedIndoors)
        {
            outdoorBatch.Add(new PowderShot(localPos, Vector3.Zero, grams, height));
            outdoorShotCount++;
            FlushOutdoorBatch();
        }

        // Emit flash light so the volumetric smoke takes the detonation flash!
        TriggerFlashLight(
            localPos + (Vector3.UnitY * 0.35f),
            strength: 90f * flashSize * flashSize,
            reach: 12f + (10f * flashSize),
            duration: PowderSmokeRules.FlashLightSeconds * 1.4f);
    }

    /// <summary>
    /// Returns combined light transmittance (0..1) between <paramref name="fromLocal"/> and <paramref name="toLocal"/>
    /// across open-air <c>engine.PowderSmoke</c> and indoor <c>engine.Smoke</c>.
    /// </summary>
    internal float VisibilityAlong(SpatialSession? session, bool isOverworld, Vector3 fromLocal, Vector3 toLocal)
    {
        float seen = 1f;
        if (isOverworld && hasOutdoorClouds)
        {
            seen *= Math.Clamp(engine.PowderSmoke.ReadAlong(fromLocal, toLocal), 0f, 1f);
        }

        if (indoorSmoke is not null && indoorSmoke.ActivePlaceCount > 0 && session is not null)
        {
            seen *= Math.Clamp(indoorSmoke.VisibilityThroughSmoke(session, fromLocal, toLocal), 0f, 1f);
        }

        return seen;
    }

    /// <summary>
    /// Batched smoke sight-blocking filter for <see cref="Creatures.CreatureModule"/> (#12436, R12436-2):
    /// tests ONLY the sightlines that already passed solid-geometry occlusion (<see cref="SightLineMask"/>) and
    /// removes every observer in <paramref name="seeing"/> unless at least one geometry-clear ray also passes smoke
    /// transmittance (<c>&gt;= PowderSmokeRules.SightHiddenBelow</c>).
    /// Costs zero allocations and zero native calls when no smoke is active.
    /// </summary>
    internal void FilterSeeingBySmoke(
        SpatialSession session,
        bool isOverworld,
        IReadOnlyList<(int Id, Vector3 EyeLocal, SightLineMask ClearLines)> observers,
        Vector3 targetMiddleLocal,
        Vector3 targetEyesLocal,
        HashSet<int> seeing)
    {
        if (observers.Count == 0 || seeing.Count == 0)
        {
            return;
        }

        bool checkOutdoor = isOverworld && hasOutdoorClouds;
        bool checkIndoor = indoorSmoke is not null && indoorSmoke.ActivePlaceCount > 0;
        if (!checkOutdoor && !checkIndoor)
        {
            return;
        }

        ReadOnlySpan<float> outdoorSeen = ReadOnlySpan<float>.Empty;
        if (checkOutdoor)
        {
            int lineCount = 0;
            for (int index = 0; index < observers.Count; index++)
            {
                SightLineMask clear = observers[index].ClearLines;
                if ((clear & SightLineMask.Middle) != 0) lineCount++;
                if ((clear & SightLineMask.Eyes) != 0) lineCount++;
            }

            if (lineCount > 0)
            {
                PowderSmokeLine[] lines = new PowderSmokeLine[lineCount];
                int write = 0;
                for (int index = 0; index < observers.Count; index++)
                {
                    (int _, Vector3 eye, SightLineMask clear) = observers[index];
                    if ((clear & SightLineMask.Middle) != 0)
                    {
                        lines[write++] = new PowderSmokeLine(eye, targetMiddleLocal);
                    }

                    if ((clear & SightLineMask.Eyes) != 0)
                    {
                        lines[write++] = new PowderSmokeLine(eye, targetEyesLocal);
                    }
                }

                outdoorSeen = engine.PowderSmoke.ReadAlong(new PowderSmokeLinesRequest(lines)).Span;
            }
        }

        int outdoorCursor = 0;
        for (int index = 0; index < observers.Count; index++)
        {
            (int id, Vector3 eye, SightLineMask clear) = observers[index];
            float seenMiddle = 0f;
            float seenEyes = 0f;

            if ((clear & SightLineMask.Middle) != 0)
            {
                seenMiddle = 1f;
                if (checkOutdoor)
                {
                    seenMiddle *= Math.Clamp(outdoorSeen[outdoorCursor++], 0f, 1f);
                }

                if (checkIndoor)
                {
                    seenMiddle *= Math.Clamp(indoorSmoke!.VisibilityThroughSmoke(session, eye, targetMiddleLocal), 0f, 1f);
                }
            }

            if ((clear & SightLineMask.Eyes) != 0)
            {
                seenEyes = 1f;
                if (checkOutdoor)
                {
                    seenEyes *= Math.Clamp(outdoorSeen[outdoorCursor++], 0f, 1f);
                }

                if (checkIndoor)
                {
                    seenEyes *= Math.Clamp(indoorSmoke!.VisibilityThroughSmoke(session, eye, targetEyesLocal), 0f, 1f);
                }
            }

            if (!PowderSmokeRules.SeesThroughSmoke(clear, seenMiddle, seenEyes))
            {
                if (seeing.Remove(id))
                {
                    sightBlockedCount++;
                }
            }
        }
    }

    /// <summary>Returns whether smoke hides a single line of sight (used for creature-vs-creature checks).</summary>
    internal bool BlocksSight(SpatialSession? session, bool isOverworld, Vector3 fromLocal, Vector3 toLocal)
    {
        float seen = VisibilityAlong(session, isOverworld, fromLocal, toLocal);
        if (PowderSmokeRules.HidesTarget(seen))
        {
            sightBlockedCount++;
            return true;
        }

        return false;
    }

    /// <summary>Immediately saves the current open-air <c>engine.PowderSmoke</c> clouds to persistence.</summary>
    internal (bool Saved, int Clouds) SaveNow()
    {
        if (saveSlot is null)
        {
            return (false, engine.PowderSmoke.Read().Length);
        }

        ReadOnlySpan<PowderSmokeCloud> live = engine.PowderSmoke.Read().Span;
        SavedPowderCloud[] saved = new SavedPowderCloud[Math.Min(live.Length, SavedPowderCloud.MostClouds)];
        for (int index = 0; index < saved.Length; index++)
        {
            saved[index] = SavedPowderCloud.FromLocal(live[index], frame);
        }

        bool ok = saveSlot.Save(saved);
        if (ok)
        {
            saveDirty = false;
            lastSavedNonEmpty = saved.Length > 0;
        }

        return (ok, saved.Length);
    }

    // --- Debug commands (craft.powder.*) ---

    internal string StatusReadout()
    {
        ReadOnlySpan<PowderSmokeCloud> clouds = engine.PowderSmoke.Read().Span;
        float totalHides = 0f;
        for (int index = 0; index < clouds.Length; index++)
        {
            totalHides += clouds[index].Hides;
        }

        int activeFlashes = 0;
        for (int index = 0; index < flashes.Length; index++)
        {
            if (flashes[index].Left > 0f)
            {
                activeFlashes++;
            }
        }

        ActiveSmokeSpace space = activeSpace();
        Vector3 eyeWorld = playerEyeWorld();
        Vector3 eyeLocal = space.IsOverworld ? frame.ToLocal(eyeWorld) : eyeWorld;
        Vector3 fwd = NormalizeOrForward(playerForward());
        float vis10m = VisibilityAlong(space.Session, space.IsOverworld, eyeLocal, eyeLocal + (fwd * SightProbeMetres));

        string saveSummary = saveSlot is null
            ? "save=disabled"
            : string.Create(CultureInfo.InvariantCulture, $"restore={saveSlot.RestoreOutcome} saves={saveSlot.Saves}");

        return string.Create(CultureInfo.InvariantCulture,
            $"powder clouds={clouds.Length} hides={totalHides:F1}m2 burnt={totalBurntGrams:F1}g outdoorShots={outdoorShotCount} indoorPuffs={indoorPuffCount} charges={chargeCount} pendingFlintlocks={pendingShots.Count} flashes={activeFlashes} sightThreshold={PowderSmokeRules.SightHiddenBelow:F2} sightBlocked={sightBlockedCount} vis10m={vis10m:F3} stirrers={outdoorStirrers.Live} rebases={rebaseCount} {saveSummary}");
    }

    internal string FireCommand(string weaponId, string equippedWeaponId, bool aimingDownSights)
    {
        string targetId = string.IsNullOrWhiteSpace(weaponId) || string.Equals(weaponId, "equipped", StringComparison.OrdinalIgnoreCase)
            ? (PowderWeaponSpecs.TryGet(equippedWeaponId, out _) ? equippedWeaponId : WeaponCatalog.FlintlockMusketId)
            : weaponId.Trim();

        if (!FirePlayerWeapon(targetId, aimingDownSights))
        {
            return $"refused: '{targetId}' is not a black-powder firearm (available: {string.Join(", ", PowderWeaponSpecs.All.Select(s => s.WeaponId))})";
        }

        PowderWeaponSpecs.TryGet(targetId, out PowderWeaponSpec spec);
        return string.Create(CultureInfo.InvariantCulture,
            $"fired {spec.WeaponId} ({spec.Ignition}) pan={spec.PanGrams:F2}g barrel={spec.BarrelGrams:F1}g; {StatusReadout()}");
    }

    internal string VolleyCommand(int count, string weaponId)
    {
        int clamped = Math.Clamp(count, MinVolleyCount, MaxVolleyCount);
        string targetId = string.IsNullOrWhiteSpace(weaponId) ? WeaponCatalog.FlintlockMusketId : weaponId.Trim();
        if (!PowderWeaponSpecs.TryGet(targetId, out PowderWeaponSpec spec))
        {
            return $"refused: '{targetId}' is not a black-powder firearm";
        }

        ActiveSmokeSpace space = activeSpace();
        Vector3 eyeWorld = playerEyeWorld();
        Vector3 fwd = NormalizeOrForward(playerForward());
        Vector3 flatFwd = NormalizeOrForward(new Vector3(fwd.X, 0f, fwd.Z));
        Vector3 right = RightOf(flatFwd);

        // Arrange the volley line across the player's field of view so every flash and bank reads clearly.
        Vector3 centreWorld = playerFeetWorld() + (flatFwd * VolleyDistanceMetres);
        Vector3 fireDir = NormalizeOrForward(flatFwd + (right * 0.25f));
        Vector3 fireRight = RightOf(fireDir);
        int lightStride = Math.Max(1, clamped / 8);

        for (int index = 0; index < clamped; index++)
        {
            float across = (index - ((clamped - 1) * 0.5f)) * VolleySpacingMetres;
            Vector3 shooterFootWorld = centreWorld + (right * across);
            float groundYWorld = space.IsOverworld
                ? groundHeightWorld(shooterFootWorld.X, shooterFootWorld.Z)
                : shooterFootWorld.Y;
            Vector3 shooterEyeWorld = new(shooterFootWorld.X, groundYWorld + VolleyEyeHeightMetres, shooterFootWorld.Z);
            Vector3 shooterEyeLocal = space.IsOverworld ? frame.ToLocal(shooterEyeWorld) : shooterEyeWorld;
            float groundYLocal = space.IsOverworld ? groundYWorld - frame.Origin.Y : groundYWorld;

            FireWeaponSpec(
                spec,
                shooterEyeLocal,
                fireDir,
                fireRight,
                aimingDownSights: false,
                space.IsOverworld,
                groundYLocal,
                space.Session,
                space.IsUnderground,
                space.VoxelSize,
                space.Bounds,
                withLight: (index % lightStride) == 0,
                flushImmediately: false);
        }

        FlushOutdoorBatch();
        return string.Create(CultureInfo.InvariantCulture,
            $"volley {clamped}x {spec.WeaponId} ({spec.Ignition}); {StatusReadout()}");
    }

    internal string ChargeCommand(float radiusMetres)
    {
        float clampedRadius = Math.Clamp(radiusMetres, PowderSmokeRules.MinChargeRadiusMetres, PowderSmokeRules.MaxChargeRadiusMetres);
        ActiveSmokeSpace space = activeSpace();
        Vector3 eyeWorld = playerEyeWorld();
        Vector3 fwd = NormalizeOrForward(playerForward());
        Vector3 flatFwd = NormalizeOrForward(new Vector3(fwd.X, 0f, fwd.Z));
        Vector3 targetWorld = playerFeetWorld() + (flatFwd * DefaultChargeDistanceMetres);
        float groundYWorld = space.IsOverworld
            ? groundHeightWorld(targetWorld.X, targetWorld.Z)
            : playerFeetWorld().Y;
        Vector3 blastWorld = new(targetWorld.X, groundYWorld + 0.6f, targetWorld.Z);
        Vector3 blastLocal = space.IsOverworld ? frame.ToLocal(blastWorld) : blastWorld;
        float groundYLocal = space.IsOverworld ? groundYWorld - frame.Origin.Y : groundYWorld;

        FireCharge(
            blastLocal,
            clampedRadius,
            space.IsOverworld,
            groundYLocal,
            space.Session,
            space.IsUnderground,
            space.VoxelSize,
            space.Bounds);

        // Emit the GPU blast flash/sparks/dust/chips cues right at the detonation spot as well.
        foreach (PresentationParticleDescriptor descriptor in Bursts.DescribeCue(Cue.Blast, blastLocal, NextSeed()))
        {
            TryEmitParticles(descriptor);
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"charge r={clampedRadius:F1}m grams={PowderSmokeRules.ChargeGramsForRadius(clampedRadius):F0}g; {StatusReadout()}");
    }

    internal string ClearCommand()
    {
        int before = engine.PowderSmoke.Read().Length;
        pendingShots.Clear();
        outdoorBatch.Clear();
        engine.PowderSmoke.Clear();
        hasOutdoorClouds = false;
        saveDirty = lastSavedNonEmpty;
        outdoorStirrers.Clear(ProductIds.PowderSmokeStirrerBase);
        ExtinguishFlashLights();
        return string.Create(CultureInfo.InvariantCulture, $"cleared {before} powder smoke cloud(s); {StatusReadout()}");
    }

    internal string SaveCommand()
    {
        (bool saved, int clouds) = SaveNow();
        return string.Create(CultureInfo.InvariantCulture, $"powder save={saved} clouds={clouds}; {StatusReadout()}");
    }

    // --- Internal mechanics ---

    private void FireWeaponSpec(
        PowderWeaponSpec spec,
        Vector3 shooterEyeLocal,
        Vector3 dir,
        Vector3 right,
        bool aimingDownSights,
        bool isOverworld,
        float groundYLocal,
        SpatialSession? indoorSession,
        bool isUnderground,
        double voxelSize,
        (Vector3 Min, Vector3 Max)? bounds,
        bool withLight,
        bool flushImmediately)
    {
        float rightOffset = spec.MuzzleRightMetres * (aimingDownSights ? AdsRightScale : 1f);
        float downOffset = spec.MuzzleDownMetres * (aimingDownSights ? AdsDownScale : 1f);
        Vector3 muzzle = shooterEyeLocal + (dir * spec.MuzzleForwardMetres) + (right * rightOffset) - (Vector3.UnitY * downOffset);

        if (spec.HasFlintlockPan)
        {
            // Stage 1: priming pan puffs upward and sparks immediately at the breech/lockplate.
            Vector3 panPos = shooterEyeLocal
                + (dir * (spec.MuzzleForwardMetres * PanForwardScale))
                + (right * (rightOffset + PanRightOffset))
                - (Vector3.UnitY * (downOffset * 0.9f));
            Vector3 panDir = NormalizeOrForward((Vector3.UnitY * PanUpBias) + (right * PanSideBias));
            float panHeight = MathF.Max(panPos.Y - groundYLocal, 0.1f);
            totalBurntGrams += spec.PanGrams;

            bool panIndoors = TryPuffIndoors(
                panPos,
                new Vector3(PowderSmokeRules.IndoorShotPuffHalfExtent * 0.6f),
                spec.PanGrams,
                PowderSmokeRules.IndoorHeatJoules(spec.PanGrams),
                isOverworld,
                isUnderground,
                indoorSession,
                voxelSize,
                bounds);

            if (!panIndoors)
            {
                outdoorBatch.Add(new PowderShot(panPos, panDir, spec.PanGrams, panHeight));
                outdoorShotCount++;
            }

            TryEmitParticles(ParticleEffects.MuzzleFlash(panPos, panDir, NextSeed(), PowderSmokeRules.PanFlashSizeMetres));
            TryEmitParticles(ParticleEffects.MuzzleSparks(panPos, panDir, NextSeed(), PowderSmokeRules.PanFlashSizeMetres, PowderSmokeRules.PanSparkCount));
            // Rising warm pan smoke curl at the frizzen/lockplate (adapted from worlds-chaos ShotEffects).
            PresentationParticleDescriptor panCurl = ParticleEffects.Impact(panPos, panDir, NextSeed(), 0.085f, new Color(0.66f, 0.63f, 0.58f, 0.34f));
            TryEmitParticles(panCurl with
            {
                SignalId = "flintlock.curl",
                BurstCount = 10u,
                MaxParticles = 10u,
                LifetimeMinSeconds = 0.30f,
                LifetimeMaxSeconds = 0.75f,
                Acceleration = new Vector3(0f, 0.8f, 0f),
                Motion = panCurl.Motion with { ConeDegrees = 42f, ConeSpeedMin = 0.25f, ConeSpeedMax = 1.1f, Drag = 3f, Wind = 0.24f },
            });
            if (withLight)
            {
                TriggerFlashLight(panPos, strength: 14f, reach: 6f, duration: PowderSmokeRules.PanFlashLightSeconds);
            }

            // Stage 2: main barrel charge discharges ~0.04 s later.
            pendingShots.Add(new PendingBarrelShot
            {
                Spec = spec,
                MuzzleLocal = muzzle,
                Direction = dir,
                Right = right,
                GroundYLocal = groundYLocal,
                IsOverworld = isOverworld,
                IsUnderground = isUnderground,
                IndoorSession = indoorSession,
                VoxelSize = voxelSize,
                Bounds = bounds,
                WithLight = withLight,
                RemainingSeconds = spec.PanDelaySeconds,
            });
        }
        else
        {
            EmitBarrelShot(
                spec,
                muzzle,
                dir,
                right,
                groundYLocal,
                isOverworld,
                isUnderground,
                indoorSession,
                voxelSize,
                bounds,
                withLight);
        }

        if (flushImmediately)
        {
            FlushOutdoorBatch();
        }
    }

    private void EmitBarrelShot(
        PowderWeaponSpec spec,
        Vector3 muzzle,
        Vector3 dir,
        Vector3 right,
        float groundYLocal,
        bool isOverworld,
        bool isUnderground,
        SpatialSession? indoorSession,
        double voxelSize,
        (Vector3 Min, Vector3 Max)? bounds,
        bool withLight)
    {
        float height = MathF.Max(muzzle.Y - groundYLocal, 0.1f);
        totalBurntGrams += spec.BarrelGrams;

        bool routedIndoors = TryPuffIndoors(
            muzzle,
            new Vector3(PowderSmokeRules.IndoorShotPuffHalfExtent),
            spec.BarrelGrams,
            spec.IndoorHeatJoules,
            isOverworld,
            isUnderground,
            indoorSession,
            voxelSize,
            bounds);

        if (!routedIndoors)
        {
            int lobes = Math.Max(1, spec.PlumeLobes);
            if (lobes == 1)
            {
                outdoorBatch.Add(new PowderShot(muzzle, dir, spec.BarrelGrams, height));
                outdoorShotCount++;
            }
            else
            {
                // Scatter arms (blunderbuss, fowler, coach gun) split their heavy charge across a broad fan.
                float lobeGrams = spec.BarrelGrams / lobes;
                float halfAngleRad = (spec.SpreadDegrees * 0.55f) * (MathF.PI / 180f);
                for (int lobe = 0; lobe < lobes; lobe++)
                {
                    float t = lobes == 1 ? 0f : ((float)lobe / (lobes - 1) * 2f) - 1f;
                    float sin = MathF.Sin(t * halfAngleRad);
                    float cos = MathF.Cos(t * halfAngleRad);
                    Vector3 lobeDir = NormalizeOrForward((dir * cos) + (right * sin));
                    outdoorBatch.Add(new PowderShot(muzzle + (right * (t * 0.08f)), lobeDir, lobeGrams, height));
                    outdoorShotCount++;
                }
            }
        }

        // Always emit GPU muzzle flash, sparks, and muzzle lamp (indoors and outdoors).
        PresentationParticleDescriptor flash = ParticleEffects.MuzzleFlash(muzzle, dir, NextSeed(), spec.FlashSizeMetres);
        PresentationParticleDescriptor sparks = ParticleEffects.MuzzleSparks(muzzle, dir, NextSeed(), spec.FlashSizeMetres, spec.SparkCount);
        if (spec.SpreadDegrees > 13f)
        {
            sparks = sparks with { Motion = sparks.Motion with { ConeDegrees = MathF.Min(spec.SpreadDegrees, 35f) } };
        }

        TryEmitParticles(flash);
        TryEmitParticles(sparks);

        // Lock-specific near-breech mechanical gas/flash cues (adapted from worlds-chaos ShotEffects, #12145):
        // revolver cylinder-gap side jets + puffs on revolving cylinders; crisp nipple cap lick on percussion caplocks.
        if (FirearmSpecs.TryGet(spec.WeaponId, out FirearmSpec firearmSpec))
        {
            Vector3 breechPos = muzzle - (dir * (spec.MuzzleForwardMetres * 0.55f));
            if (firearmSpec.HasCylinderGap)
            {
                EmitCylinderGap(breechPos, right);
            }
            else if (firearmSpec.UsesPercussionCap)
            {
                EmitPercussionCapFlash(breechPos, dir, right);
            }
        }

        if (withLight)
        {
            float size = spec.FlashSizeMetres;
            TriggerFlashLight(
                muzzle + (dir * (size * 0.4f)),
                strength: 60f * size * size,
                reach: 9f + (9f * size),
                duration: PowderSmokeRules.FlashLightSeconds);
        }
    }

    private bool TryPuffIndoors(
        Vector3 localPos,
        Vector3 halfExtents,
        float powderGrams,
        float heatJoules,
        bool isOverworld,
        bool isUnderground,
        SpatialSession? indoorSession,
        double voxelSize,
        (Vector3 Min, Vector3 Max)? bounds)
    {
        if (indoorSmoke is null || indoorSession is null)
        {
            return false;
        }

        bool requireIndoorCheck = isOverworld && !isUnderground;
        VoxelPlace? place = indoorSmoke.PuffSmoke(
            indoorSession,
            localPos,
            halfExtents,
            PowderSmokeRules.IndoorSmokeGrams(powderGrams),
            heatJoules,
            steamGrams: 0f,
            isOverworld: isOverworld,
            isUnderground: isUnderground,
            voxelSize: voxelSize,
            bounds: bounds,
            requireIndoor: requireIndoorCheck);

        if (place is not null)
        {
            indoorPuffCount++;
            return true;
        }

        return false;
    }

    private void StepPendingFlintlocks(float dt)
    {
        if (pendingShots.Count == 0 || dt <= 0f)
        {
            return;
        }

        for (int index = pendingShots.Count - 1; index >= 0; index--)
        {
            PendingBarrelShot shot = pendingShots[index];
            shot.RemainingSeconds -= dt;
            if (shot.RemainingSeconds > 0f)
            {
                continue;
            }

            pendingShots.RemoveAt(index);
            EmitBarrelShot(
                shot.Spec,
                shot.MuzzleLocal,
                shot.Direction,
                shot.Right,
                shot.GroundYLocal,
                shot.IsOverworld,
                shot.IsUnderground,
                shot.IndoorSession,
                shot.VoxelSize,
                shot.Bounds,
                shot.WithLight);
        }
    }

    private void FlushOutdoorBatch()
    {
        if (outdoorBatch.Count == 0)
        {
            return;
        }

        engine.PowderSmoke.Fire(new PowderShotsRequest(outdoorBatch.ToArray()));
        outdoorBatch.Clear();
        hasOutdoorClouds = true;
        saveDirty = true;
    }

    private void CreateFlashLights()
    {
        if (lightsCreated)
        {
            return;
        }

        for (int index = 0; index < flashLights.Length; index++)
        {
            flashLights[index] = engine.Graphics.CreateLight(BuildFlashLightRequest(index));
        }

        lightsCreated = true;
    }

    private void TriggerFlashLight(Vector3 at, float strength, float reach, float duration)
    {
        if (!lightsCreated)
        {
            return;
        }

        int index = nextFlashLight;
        nextFlashLight = (nextFlashLight + 1) % flashLights.Length;
        flashes[index] = new FlashSlot
        {
            At = at,
            Strength = strength,
            Reach = MathF.Max(reach, 1f),
            Duration = MathF.Max(duration, 0.01f),
            Left = MathF.Max(duration, 0.01f),
        };
        engine.Graphics.UpdateLight(new LightUpdateRequest(flashLights[index], BuildFlashLightRequest(index)));
    }

    private void StepFlashLights(float dt)
    {
        if (!lightsCreated || dt <= 0f)
        {
            return;
        }

        for (int index = 0; index < flashes.Length; index++)
        {
            if (flashes[index].Left <= 0f)
            {
                continue;
            }

            flashes[index].Left = MathF.Max(0f, flashes[index].Left - dt);
            engine.Graphics.UpdateLight(new LightUpdateRequest(flashLights[index], BuildFlashLightRequest(index)));
        }
    }

    private void ExtinguishFlashLights()
    {
        if (!lightsCreated)
        {
            return;
        }

        for (int index = 0; index < flashes.Length; index++)
        {
            if (flashes[index].Left <= 0f)
            {
                continue;
            }

            flashes[index].Left = 0f;
            engine.Graphics.UpdateLight(new LightUpdateRequest(flashLights[index], BuildFlashLightRequest(index)));
        }
    }

    private LightRequest BuildFlashLightRequest(int index)
    {
        FlashSlot slot = flashes[index];
        float share = slot.Duration > 0f
            ? MathF.Pow(Math.Clamp(slot.Left / slot.Duration, 0f, 1f), PowderSmokeRules.FlashLightFadeExponent)
            : 0f;
        return new LightRequest(
            ProductIds.PowderFlashLightBase + (ulong)index,
            false,
            0UL,
            new LightDescriptor(
                LightKind.Point,
                FlashColour,
                slot.Strength * share,
                share > 0.001f,
                slot.At,
                Vector3.UnitY,
                true,
                MathF.Max(slot.Reach, 1f),
                2f,
                0f,
                0f,
                LightShadowIntent.Disabled));
    }

    private void RestoreSavedClouds()
    {
        if (saveSlot is null)
        {
            return;
        }

        SaveRestoreDecision<IReadOnlyList<SavedPowderCloud>> decision = saveSlot.Restore();
        if (decision is not { Outcome: SaveRestoreOutcome.Restored, State: IReadOnlyList<SavedPowderCloud> saved } || saved.Count == 0)
        {
            return;
        }

        PowderSmokeCloud[] restored = new PowderSmokeCloud[saved.Count];
        for (int index = 0; index < saved.Count; index++)
        {
            restored[index] = saved[index].ToLocal(frame);
        }

        engine.PowderSmoke.Restore(new PowderSmokeCloudsRequest(restored));
        hasOutdoorClouds = true;
        lastSavedNonEmpty = true;
    }

    private void FlushSave()
    {
        if (saveSlot is null)
        {
            return;
        }

        if (!saveDirty && !hasOutdoorClouds && !lastSavedNonEmpty)
        {
            return;
        }

        _ = SaveNow();
    }

    private void OnRebased(Vector3 offset)
    {
        if (disposed)
        {
            return;
        }

        rebaseCount++;
        engine.PowderSmoke.Shift(offset);

        for (int index = 0; index < pendingShots.Count; index++)
        {
            PendingBarrelShot shot = pendingShots[index];
            if (!shot.IsOverworld)
            {
                continue;
            }

            shot.MuzzleLocal += offset;
            shot.GroundYLocal += offset.Y;
        }

        if (lightsCreated)
        {
            for (int index = 0; index < flashes.Length; index++)
            {
                if (flashes[index].Left <= 0f)
                {
                    continue;
                }

                flashes[index].At += offset;
                engine.Graphics.UpdateLight(new LightUpdateRequest(flashLights[index], BuildFlashLightRequest(index)));
            }
        }
    }

    private void EmitCylinderGap(Vector3 at, Vector3 right)
    {
        for (int sign = -1; sign <= 1; sign += 2)
        {
            Vector3 outwards = right * sign;
            Vector3 lip = at + (outwards * 0.022f);
            PresentationParticleDescriptor jet = ParticleEffects.MuzzleFlash(lip, outwards, NextSeed(), 0.036f);
            TryEmitParticles(jet with
            {
                SignalId = "revolver.gap",
                BurstCount = 3u,
                MaxParticles = 3u,
                LifetimeMinSeconds = 0.026f,
                LifetimeMaxSeconds = 0.048f,
                Motion = jet.Motion with { ConeDegrees = 20f, ConeSpeedMin = 0.42f, ConeSpeedMax = 1.25f },
            });
            PresentationParticleDescriptor puff = ParticleEffects.Impact(lip, outwards, NextSeed(), 0.056f, new Color(0.55f, 0.54f, 0.49f, 0.24f));
            TryEmitParticles(puff with
            {
                SignalId = "revolver.gap-smoke",
                BurstCount = 4u,
                MaxParticles = 4u,
                LifetimeMinSeconds = 0.14f,
                LifetimeMaxSeconds = 0.42f,
                Acceleration = new Vector3(0f, 0.9f, 0f),
                Motion = puff.Motion with { ConeDegrees = 24f, ConeSpeedMin = 0.30f, ConeSpeedMax = 0.78f, Drag = 4f },
            });
        }
    }

    private void EmitPercussionCapFlash(Vector3 at, Vector3 forward, Vector3 right)
    {
        Vector3 up = Vector3.Normalize(Vector3.Cross(right, forward));
        Vector3 outwards = NormalizeOrForward(up + (right * 0.85f));
        PresentationParticleDescriptor snap = ParticleEffects.MuzzleFlash(at + (right * 0.02f), outwards, NextSeed(), 0.038f);
        TryEmitParticles(snap with
        {
            SignalId = "percussion.cap",
            BurstCount = 3u,
            MaxParticles = 3u,
            LifetimeMinSeconds = 0.030f,
            LifetimeMaxSeconds = 0.052f,
            Motion = snap.Motion with { ConeDegrees = 36f, ConeSpeedMin = 0.28f, ConeSpeedMax = 0.78f },
        });
    }

    private void TryEmitParticles(PresentationParticleDescriptor descriptor)
    {
        try
        {
            engine.Presentation.EmitParticles(descriptor);
        }
        catch (EngineCallException)
        {
            // Keep gameplay running if the renderer particle budget is saturated.
        }
    }

    private ulong NextSeed() => Bursts.Seed(unchecked(++particleSeed * 0x9E37_79B9_7F4A_7C15UL));

    private static Vector3 NormalizeOrForward(Vector3 value) =>
        value.LengthSquared() > 1e-6f ? Vector3.Normalize(value) : -Vector3.UnitZ;

    private static Vector3 RightOf(Vector3 forward)
    {
        Vector3 cross = Vector3.Cross(forward, Vector3.UnitY);
        return cross.LengthSquared() > 1e-6f ? Vector3.Normalize(cross) : Vector3.UnitX;
    }
}
