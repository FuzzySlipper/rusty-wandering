using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyChemistry.Casting;
using RustyChemistry.Content;
using RustyChemistry.Simulation;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Chemistry;

/// <summary>
/// Owns world fire simulation on the Engine's <c>engine.Fire</c> service (#12405) and retains the <c>rusty-chemistry</c>
/// kernel lazily for Bagua hexagram casting (#10529) and its non-fire quantities (<c>charge</c>, <c>gust</c>, <c>bind</c>,
/// <c>moisture</c>, <c>heat</c>, <c>smoke</c>) alone.
/// <list type="bullet">
/// <item>Grass, trees (<see cref="BlockId.TreeCore"/>), timber houses (<see cref="BlockId.Log"/>, <see cref="BlockId.Planks"/>)
/// and glass windows (<see cref="BlockId.Glass"/>) burn on <c>engine.Fire</c> with weather wind, rain, and snow damping;</item>
/// <item>Burnt changes write back to <see cref="TerrainWorld"/> under the overlay edit-budget reserve via
/// <see cref="FireWriteBack"/> and heal over days through <see cref="BurnScars"/> (save format unchanged);</item>
/// <item>Visuals run on GPU <see cref="FirePresentation"/> plus lightweight projected char/ember decals (<see cref="GrassFireLook"/>);</item>
/// <item>The <c>rusty-chemistry</c> kernel runs zero fire rules and loads/steps only while Bagua casts or an overlay are active.</item>
/// </list>
/// </summary>
internal sealed class ChemistryModule : IProductModule
{
    private const int CellsPerChunk = ChemistryField.ChunkSize * ChemistryField.ChunkSize * ChemistryField.ChunkSize;
    private const int ChunkShift = 4;
    private const int TileSide = 16;
    private const int TileColumns = TileSide * TileSide;

    /// <summary>Burnt cells waiting for a terrain write; beyond this the oldest are dropped.</summary>
    private const int MostWaiting = 4096;

    /// <summary>Chunk columns whose surface band is cached for the lazy casting field.</summary>
    private const int MostBands = 1024;

    /// <summary>Height range scanned above/below recipe surface when igniting a world column (catches grass, trees, and houses).</summary>
    private const int IgniteSearchAbove = 16;
    private const int IgniteSearchBelow = 4;

    // Timing/sizing constants for IgniteAt (cast-bridge constants live in CastFireBridge).
    private const float IgniteTorchWatts = CastFireBridge.DefaultTorchWatts;
    private const double IgniteTorchSeconds = 5.0;
    private const float IgniteFlareJoules = CastFireBridge.DefaultFlareJoules;
    private static readonly Vector3 IgniteFlareHalf = new(0.6f, 0.6f, 0.6f);

    // Separate-space (cave/dungeon) engine.Fire presentation and campfire defaults (#12339).
    private const int SeparateFireLamps = 6;
    private const int SeparateFireShadowedLamps = 2;
    private const float SeparateFireLampReach = 12f;
    private const float SeparateFireHeight = 1.0f;
    private const int SeparateFirePresentationSeed = 2;
    private const double CampfireTorchSeconds = 12.0;
    private const float CampfireFlareJoules = 300_000f;
    private const float CampfireAheadMetres = 3.5f;
    private static readonly Vector3 CampfireFlareHalf = new(1.2f, 1.0f, 1.2f);

    /// <summary>Most non-resident open-ground tiles sampled from the recipe per update, keeping updates spike-free.</summary>
    private const int MaxRecipeTilesPerUpdate = 2;

    /// <summary>Water depth (mm) splashed on active open-air burning spots when fresh snow cover suddenly arrives.</summary>
    private const float SnowArrivalWetMm = 1.2f;
    private static readonly Vector3 SnowWetHalf = new(1.0f, 1.0f, 1.0f);

    /// <summary>Running mean retention for update cost readouts.</summary>
    private const double StepCostKept = 0.9;
    private const double WorstUpdateKept = 0.995;

    private readonly IEngineContext engine;
    private readonly TerrainWorld terrain;
    private readonly WeatherModule weather;
    private readonly WorldFrame frame;
    private readonly Func<Vector3> playerWorld;
    private readonly Func<Vector3> playerFeet;
    private readonly Func<Vector3> playerForward;
    private readonly Func<bool> away;
    private readonly Func<ActiveSmokeSpace> activeSpace;
    private readonly Func<double> snowCover;
    private readonly ChemistrySettings settings;
    private readonly ChemistryPack pack;
    private readonly BlockChemistry blocks;
    private readonly GrassFireLook look;
    private readonly BurnScars scars;
    private readonly Caster caster = new();
    private readonly QuantityOverlay overlay;
    private readonly CastWatch watch;
    private readonly CastLook castLook;
    private readonly int heatQuantity, moistureQuantity, chargeQuantity;

    // Engine fire state (overworld walking session + lazy separate cave/dungeon session).
    private Fire? engineFire;
    private SpatialSession? fireSession;
    private Fire? separateFire;
    private SpatialSession? separateFireSession;
    private Action? separateFireRefresh;
    private FirePresentation? separateFirePresentation;
    private readonly List<ActiveTorch> separateTorches = [];
    private FirePace firePace = FirePace.Wandering;
    private WorldFireWeather? appliedFireWeather;
    private Vector3? windOverride;
    private readonly List<ActiveTorch> activeTorches = [];
    private ulong nextTorchId = 1;
    private double fireTimeSeconds;
    private double sinceFireWeather;
    private readonly float[] tileHeights = new float[TileColumns];
    private readonly uint[] tileSlots = new uint[TileColumns];
    private readonly uint[] tileCovers = new uint[TileColumns];
    private readonly Queue<(VoxelAddress Cell, FireWriteBackRule Rule)> waiting = [];

    // Lazy Bagua casting field state (zero fire simulation; active only during casts or quantity overlay).
    private readonly ushort[] chunkMaterials = new ushort[CellsPerChunk], chunkBlocks = new ushort[CellsPerChunk];
    private readonly Dictionary<(int X, int Z), SurfaceBand> bands = [];
    private readonly StepHandoff<CastStepResult> handoff = new();
    private ChemistryField field;
    private ChemistryAmbient? appliedCastAmbient;
    private bool castingActive;
    private bool inline;
    private double owed, sinceCastAmbient, sinceWrite, castStepMilliseconds;
    private float playerGroundMoisture;
    private long written, dropped, refused;
    private string lastRefusal = "none";
    private (long Step, Dictionary<Cell, float[]> Kept)? changesFrom;
    private double updateMilliseconds, worstUpdateMilliseconds;
    private readonly List<string> lastLoads = [];
    private Deferral loadDeferral;

    /// <summary>Cached chemistry moisture (0..1) of the ground cell beneath the player's stance-aware feet (#11275).</summary>
    internal float PlayerGroundMoisture => playerGroundMoisture;

    /// <summary>Maps stance-aware player feet to the chemistry ground cell beneath them (#11275).</summary>
    internal static Cell GroundCellUnderFeet(Vector3 feet)
    {
        (long x, long y, long z) = PlayerFooting.UnderfootCell(feet);
        return new Cell((int)x, (int)y, (int)z);
    }

    private enum UpdatePart
    {
        Fire,
        Take,
        Follow,
        Write,
        Reload,
        Look,
        Overlay,
    }

    private readonly double[] worstPart = new double[Enum.GetValues<UpdatePart>().Length];
    private readonly double[] lastPart = new double[Enum.GetValues<UpdatePart>().Length];

    private readonly record struct ActiveTorch(ulong Id, Vector3 WorldPosition, double ExpiresAt);

    private sealed record CastStepResult(CastSeen Seen, IReadOnlyList<CastOperation> Landed, double Milliseconds);

    /// <param name="snowCover">The snow cover's share of the ground where the player stands, 0..1.</param>
    /// <param name="fogVolumes">Tells the sky whether outdoor fog volumes stand in the open world.</param>
    /// <param name="store">Where the scars' ledger is saved.</param>
    internal ChemistryModule(IEngineContext engine, ProductContent content, ProductStore store, TerrainWorld terrain, WeatherModule weather,
        WorldFrame frame, Func<Vector3> playerWorld, Func<Vector3> playerFeet, Func<Vector3> playerForward, Func<bool> away,
        Func<ActiveSmokeSpace> activeSpace, Func<double> snowCover, Action<bool> fogVolumes)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        ArgumentNullException.ThrowIfNull(content);
        this.terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        this.weather = weather ?? throw new ArgumentNullException(nameof(weather));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.playerWorld = playerWorld ?? throw new ArgumentNullException(nameof(playerWorld));
        this.playerFeet = playerFeet ?? throw new ArgumentNullException(nameof(playerFeet));
        this.playerForward = playerForward ?? throw new ArgumentNullException(nameof(playerForward));
        this.away = away ?? throw new ArgumentNullException(nameof(away));
        this.activeSpace = activeSpace ?? throw new ArgumentNullException(nameof(activeSpace));
        this.snowCover = snowCover ?? throw new ArgumentNullException(nameof(snowCover));
        settings = ChemistrySettings.Parse(content.ReadText(ChemistrySettings.ContentPath));
        pack = ChemistryPack.Read(content.ReadText(settings.PackPath));
        blocks = new BlockChemistry(settings, pack);
        scars = new BurnScars(engine, store, terrain.SaveIdentity, new TerrainScarSurface(terrain), settings.Scars,
            cells => look?.ClearBurntGroundDecals(cells));
        look = new GrassFireLook(engine, frame, fogVolumes, cell => scars.IsScarBlock(terrain.MaterialAt(cell)));
        heatQuantity = pack.Quantity("heat");
        moistureQuantity = pack.Quantity("moisture");
        chargeQuantity = pack.Quantity("charge");
        Formulas = Formula.ReadList(content.ReadText(settings.Casting.FormulasPath), pack, settings.Casting.FormulasPath);
        foreach (OverlaySetting shown in settings.Overlays)
        {
            pack.Quantity(shown.Quantity);
        }

        int air = blocks.Air, water = pack.Material(settings.WaterMaterial);
        overlay = new QuantityOverlay(engine, frame, material => material == air ? OverlayCell.Open
            : material == water ? OverlayCell.Translucent : OverlayCell.Opaque);
        watch = new CastWatch(settings.CastLooks, pack);
        castLook = new CastLook(engine, frame, settings, pack);
        field = NewField();
        terrain.Edited += Reload;
    }

    /// <summary>The casting field's pack, which Bagua casts name their quantities in.</summary>
    internal ChemistryPack Pack => pack;

    internal ChemistrySettings Settings => settings;

    /// <summary>The compiled formulas the game carries (#10529), which cast without any grammar.</summary>
    internal IReadOnlyList<Formula> Formulas { get; }

    /// <summary>The quantity the overlay shows, or null.</summary>
    internal OverlaySetting? Overlay => overlay.Shown;

    /// <summary>The overlay's objects, for the product's appearance snapshot.</summary>
    internal IEnumerable<AppearanceFact> OverlayFacts => overlay.Facts;

    /// <summary>Active still-air fire spread pace preset (<see cref="FirePace.Default"/> vs <see cref="FirePace.Wandering"/>).</summary>
    internal FirePace Pace => firePace;

    /// <summary>Live <c>engine.Fire</c> instance on the walking terrain session, or null when not yet created (#12339).</summary>
    internal Fire? ActiveEngineFire => engineFire;

    /// <summary>Live <c>engine.Fire</c> instance on an active separate cave/dungeon session, or null when idle (#12339).</summary>
    internal Fire? ActiveSeparateFire => separateFire;

    /// <summary>Returns the live <c>engine.Fire</c> bound to <paramref name="session"/>, or null when none is active (#12339).</summary>
    internal Fire? FireForSession(SpatialSession session)
    {
        if (engineFire is not null && ReferenceEquals(fireSession, session))
        {
            return engineFire;
        }

        if (separateFire is not null && ReferenceEquals(separateFireSession, session))
        {
            return separateFire;
        }

        return null;
    }

    /// <summary>All currently active (session, fire) pairs across overworld and separate cave/dungeon spaces (#12339).</summary>
    internal IEnumerable<(SpatialSession Session, Fire Fire)> ActiveFires
    {
        get
        {
            if (fireSession is not null && engineFire is not null)
            {
                yield return (fireSession, engineFire);
            }

            if (separateFireSession is not null && separateFire is not null)
            {
                yield return (separateFireSession, separateFire);
            }
        }
    }

    /// <summary>Last weather state pushed to <c>engine.Fire</c>, including any diagnostic wind override (#12339).</summary>
    internal WorldFireWeather? CurrentFireWeather => appliedFireWeather;

    /// <summary>Raised whenever an <c>engine.Fire</c> on a spatial session is created, reset, or disposed (#12339).</summary>
    internal event Action<SpatialSession, Fire?>? SessionFireChanged;

    /// <summary>Releases what the overlay replaced, once a snapshot without it is published.</summary>
    internal void AfterAppearanceSnapshot() => overlay.AfterAppearanceSnapshot();

    /// <summary>Where the last update's time went (#10907), its parts of half a millisecond or more.</summary>
    internal string LastTiming => string.Join(" ", Enum.GetValues<UpdatePart>().Where(part => lastPart[(int)part] >= 0.5d)
        .Select(part => string.Create(CultureInfo.InvariantCulture, $"{part}={lastPart[(int)part]:F1}"))
        .Concat(lastLoads.Count > 0 ? [$"loads[{string.Join(",", lastLoads)}]"] : []));

    public void Start() => scars.Start();

    public void Update(ProductStep step)
    {
        long began = Stopwatch.GetTimestamp();
        UpdateOnThread(step);
        double milliseconds = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        updateMilliseconds = (updateMilliseconds * StepCostKept) + (milliseconds * (1d - StepCostKept));
        worstUpdateMilliseconds = Math.Max(worstUpdateMilliseconds * WorstUpdateKept, milliseconds);
    }

    public void Restart()
    {
        handoff.Discard();
        caster.Clear();
        watch.Clear();
        field = NewField();
        appliedCastAmbient = null;
        castingActive = false;
        owed = 0;
        waiting.Clear();
        bands.Clear();
        playerGroundMoisture = 0f;
        DisposeSeparateFire();
        DisposeEngineFire();
        look.Hide();
        castLook.Hide();
    }

    public void Dispose()
    {
        Idle();
        terrain.Edited -= Reload;
        DisposeSeparateFire();
        DisposeEngineFire();
        look.Dispose();
        castLook.Dispose();
        overlay.Dispose();
        scars.Flush();
    }

    /// <summary>
    /// Detaches all places and disposes any <c>engine.Fire</c> bound to <paramref name="session"/>. Must be called
    /// strictly before a separate cave/dungeon or debug-room <see cref="SpatialSession"/> is disposed (#12339).
    /// </summary>
    internal void DisposeSessionFire(SpatialSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (ReferenceEquals(separateFireSession, session))
        {
            DisposeSeparateFire();
        }

        if (ReferenceEquals(fireSession, session))
        {
            DisposeEngineFire();
        }
    }

    /// <summary>Resets <c>engine.Fire</c> cleanly on the current session (clears dampness, active fires, and decals for controlled tests).</summary>
    internal string ResetFire()
    {
        ActiveSmokeSpace space = activeSpace();
        if (!space.IsOverworld && space.Session is not null)
        {
            DisposeSeparateFire();
            bool separateReady = EnsureSeparateFire(space);
            return separateReady
                ? $"engine.Fire reset on separate session (pace={firePace.ToString().ToLowerInvariant()})"
                : "refused: separate spatial session is not ready";
        }

        DisposeEngineFire();
        waiting.Clear();
        bool ready = EnsureFire();
        return ready
            ? $"engine.Fire reset (pace={firePace.ToString().ToLowerInvariant()})"
            : "refused: walking terrain session is not ready";
    }

    /// <summary>Switches still-air fire pace between Engine <see cref="FireMatters"/> defaults and Wandering-tuned <c>Skin</c>/<c>Creeps</c>.</summary>
    internal string SetPace(string name)
    {
        FirePace? parsed = name.ToLowerInvariant() switch
        {
            "default" => FirePace.Default,
            "wandering" => FirePace.Wandering,
            _ => null,
        };
        if (parsed is null)
        {
            return $"refused: unknown fire pace '{name}'; expected default or wandering (currently {firePace.ToString().ToLowerInvariant()})";
        }

        firePace = parsed.Value;
        FireMatter[] matters = WorldFireMatters.For(firePace);
        if (engineFire is not null)
        {
            engine.Fire.SetMatters(engineFire, matters);
        }

        if (separateFire is not null)
        {
            engine.Fire.SetMatters(separateFire, matters);
        }

        return $"fire pace={firePace.ToString().ToLowerInvariant()}";
    }

    /// <summary>Sets a diagnostic wind override in m/s for <c>engine.Fire</c>, or clears it with <c>auto</c>.</summary>
    internal string SetWindOverride(Vector3? wind)
    {
        windOverride = wind;
        appliedFireWeather = null;
        if (engineFire is not null)
        {
            SyncFireWeather(playerWorld(), force: true);
        }

        return wind is Vector3 v
            ? string.Create(CultureInfo.InvariantCulture, $"fire wind override=({v.X:0.00},{v.Z:0.00}) m/s")
            : "fire wind=weather";
    }

    /// <summary>Comparison toggle for the lazy Bagua casting field's worker hand-off.</summary>
    internal string SetInline(bool on)
    {
        inline = on;
        return $"casting field steps {(on ? "on the update (inline)" : "on the worker")}";
    }

    /// <summary>Lights the top surface at world column (x, z) (or at feet height in a separate cave/dungeon session) on <c>engine.Fire</c>.</summary>
    internal string IgniteAt(double x, double z)
    {
        ActiveSmokeSpace space = activeSpace();
        if (!space.IsOverworld && space.Session is not null)
        {
            return IgniteAt3D(x, playerFeet().Y + 0.5, z);
        }

        if (!EnsureFire())
        {
            return "refused: walking terrain session is not ready";
        }

        long cellX = (long)Math.Floor(x), cellZ = (long)Math.Floor(z);
        long topY = TopSolidY(cellX, cellZ);
        BlockId topBlock = (BlockId)terrain.MaterialAt(new VoxelAddress(cellX, topY, cellZ));
        Vector3 torchWorld = new((float)(cellX + 0.5), (float)(topY + 1.15), (float)(cellZ + 0.5));
        HoldTorch(torchWorld, IgniteTorchWatts, IgniteTorchSeconds);
        engine.Fire.Flare(engineFire!, frame.ToLocal(torchWorld), IgniteFlareHalf, IgniteFlareJoules);
        return string.Create(CultureInfo.InvariantCulture,
            $"lit {topBlock} at {cellX},{topY},{cellZ} on engine.Fire ({IgniteTorchWatts:0} W for {IgniteTorchSeconds:0.#}s, pace={firePace.ToString().ToLowerInvariant()})");
    }

    /// <summary>Holds a timed torch and flare at exact 3D coordinates (x, y, z) on the active session's <c>engine.Fire</c> (#12339).</summary>
    internal string IgniteAt3D(double x, double y, double z)
    {
        ActiveSmokeSpace space = activeSpace();
        Vector3 pos = new((float)x, (float)y, (float)z);
        if (!space.IsOverworld && space.Session is not null)
        {
            if (!EnsureSeparateFire(space))
            {
                return "refused: separate spatial session is not ready";
            }

            HoldSeparateTorch(pos, IgniteTorchWatts, IgniteTorchSeconds);
            engine.Fire.Flare(separateFire!, pos, IgniteFlareHalf, IgniteFlareJoules);
            return string.Create(CultureInfo.InvariantCulture,
                $"lit separate session at {x:0.##},{y:0.##},{z:0.##} on engine.Fire ({IgniteTorchWatts:0} W for {IgniteTorchSeconds:0.#}s, pace={firePace.ToString().ToLowerInvariant()})");
        }

        if (!EnsureFire())
        {
            return "refused: walking terrain session is not ready";
        }

        HoldTorch(pos, IgniteTorchWatts, IgniteTorchSeconds);
        engine.Fire.Flare(engineFire!, frame.ToLocal(pos), IgniteFlareHalf, IgniteFlareJoules);
        return string.Create(CultureInfo.InvariantCulture,
            $"lit overworld at {x:0.##},{y:0.##},{z:0.##} on engine.Fire ({IgniteTorchWatts:0} W for {IgniteTorchSeconds:0.#}s, pace={firePace.ToString().ToLowerInvariant()})");
    }

    /// <summary>
    /// Places a small 2x1x2 stack of <see cref="BlockId.Log"/> voxels ahead of the player in the active session
    /// and lights it strictly through that session's <c>engine.Fire</c> with zero manual smoke injection (#12339).
    /// </summary>
    internal string CampfireAhead()
    {
        Vector3 forward = playerForward();
        Vector3 flatForward = new(forward.X, 0f, forward.Z);
        flatForward = flatForward.LengthSquared() > 1e-4f ? Vector3.Normalize(flatForward) : Vector3.UnitZ;
        Vector3 target = playerFeet() + (flatForward * CampfireAheadMetres);
        return CampfireAt(target.X, target.Y, target.Z);
    }

    /// <summary>
    /// Places a small 2x1x2 stack of <see cref="BlockId.Log"/> voxels at (<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>)
    /// in the active session (overworld or separate cave/dungeon) and lights it strictly through that session's
    /// <c>engine.Fire</c> with zero manual smoke injection (#12339).
    /// </summary>
    internal string CampfireAt(double x, double y, double z)
    {
        ActiveSmokeSpace space = activeSpace();
        if (space.Session is null)
        {
            return "refused: no active spatial session";
        }

        Vector3 target = new((float)x, (float)y, (float)z);

        double voxelSize = space.VoxelSize > 0.01 ? space.VoxelSize : TerrainConstants.VoxelSize;
        long baseX = (long)Math.Floor(target.X / voxelSize);
        long baseY = (long)Math.Floor(target.Y / voxelSize);
        long baseZ = (long)Math.Floor(target.Z / voxelSize);

        if (!space.IsOverworld)
        {
            if (!EnsureSeparateFire(space))
            {
                return "refused: separate spatial session is not ready";
            }

            List<VoxelEdit> edits = [];
            for (long dz = 0; dz < 2; dz++)
            {
                for (long dx = 0; dx < 2; dx++)
                {
                    edits.Add(new VoxelEdit(0, VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(baseX + dx, baseY, baseZ + dz), (uint)BlockId.Log));
                    edits.Add(new VoxelEdit(0, VoxelEditKind.Clear, new Rusty.Engine.VoxelAddress(baseX + dx, baseY + 1, baseZ + dz), 0));
                    edits.Add(new VoxelEdit(0, VoxelEditKind.Clear, new Rusty.Engine.VoxelAddress(baseX + dx, baseY + 2, baseZ + dz), 0));
                }
            }

            engine.Voxel.ApplyEdits(new VoxelEditTransaction(space.Session, edits.ToArray()));
            space.RefreshVisuals?.Invoke();

            Vector3 centre = new((float)((baseX + 1.0) * voxelSize), (float)((baseY + 1.15) * voxelSize), (float)((baseZ + 1.0) * voxelSize));
            HoldSeparateTorch(centre, IgniteTorchWatts, CampfireTorchSeconds);
            engine.Fire.Flare(separateFire!, centre, CampfireFlareHalf, CampfireFlareJoules);
            return string.Create(CultureInfo.InvariantCulture,
                $"cave campfire placed (4 Log voxels at {baseX},{baseY},{baseZ}) and lit at {centre.X:0.##},{centre.Y:0.##},{centre.Z:0.##} on separate engine.Fire");
        }

        if (!EnsureFire())
        {
            return "refused: walking terrain session is not ready";
        }

        List<VoxelAddress> cells =
        [
            new(baseX, baseY, baseZ),
            new(baseX + 1, baseY, baseZ),
            new(baseX, baseY, baseZ + 1),
            new(baseX + 1, baseY, baseZ + 1),
        ];
        TerrainWorldEditResult placed = terrain.TryEditCells(cells, TerrainEditKind.Set, (ushort)BlockId.Log);
        if (placed is not TerrainWorldEditApplied)
        {
            return $"refused: could not place campfire logs ({TerrainWorldEditResult.Format(placed)})";
        }

        Vector3 overworldCentre = new((float)(baseX + 1.0), (float)(baseY + 1.15), (float)(baseZ + 1.0));
        HoldTorch(overworldCentre, IgniteTorchWatts, CampfireTorchSeconds);
        engine.Fire.Flare(engineFire!, frame.ToLocal(overworldCentre), CampfireFlareHalf, CampfireFlareJoules);
        return string.Create(CultureInfo.InvariantCulture,
            $"overworld campfire placed (4 Log voxels at {baseX},{baseY},{baseZ}) and lit at {overworldCentre.X:0.##},{overworldCentre.Y:0.##},{overworldCentre.Z:0.##} on engine.Fire");
    }

    /// <summary>Fills a box around coordinates (x, y, z) with flames on the active session's <c>engine.Fire</c>.</summary>
    internal string FlareAt(double x, double y, double z, float radius, float joules)
    {
        float clampedRadius = Math.Clamp(radius, 0.5f, 8f);
        float clampedJoules = Math.Clamp(joules, 1_000f, 5_000_000f);
        ActiveSmokeSpace space = activeSpace();
        if (!space.IsOverworld && space.Session is not null)
        {
            if (!EnsureSeparateFire(space))
            {
                return "refused: separate spatial session is not ready";
            }

            engine.Fire.Flare(separateFire!, new Vector3((float)x, (float)y, (float)z), new Vector3(clampedRadius), clampedJoules);
            return string.Create(CultureInfo.InvariantCulture, $"flare (separate) at {x:0.#},{y:0.#},{z:0.#} r={clampedRadius:0.#} {clampedJoules:0} J");
        }

        if (!EnsureFire())
        {
            return "refused: walking terrain session is not ready";
        }

        Vector3 local = frame.ToLocal(x, y, z);
        engine.Fire.Flare(engineFire!, local, new Vector3(clampedRadius), clampedJoules);
        return string.Create(CultureInfo.InvariantCulture, $"flare at {x:0.#},{y:0.#},{z:0.#} r={clampedRadius:0.#} {clampedJoules:0} J");
    }

    /// <summary>Splashes water (mm) over a box around coordinates (x, y, z) on the active session's <c>engine.Fire</c>.</summary>
    internal string WetAt(double x, double y, double z, float radius, float waterMm)
    {
        float clampedRadius = Math.Clamp(radius, 0.5f, 12f);
        float clampedWater = Math.Clamp(waterMm, 0.1f, 20f);
        ActiveSmokeSpace space = activeSpace();
        if (!space.IsOverworld && space.Session is not null)
        {
            if (!EnsureSeparateFire(space))
            {
                return "refused: separate spatial session is not ready";
            }

            engine.Fire.Wet(separateFire!, new Vector3((float)x, (float)y, (float)z), new Vector3(clampedRadius), clampedWater);
            return string.Create(CultureInfo.InvariantCulture, $"wet (separate) at {x:0.#},{y:0.#},{z:0.#} r={clampedRadius:0.#} {clampedWater:0.##} mm");
        }

        if (!EnsureFire())
        {
            return "refused: walking terrain session is not ready";
        }

        Vector3 local = frame.ToLocal(x, y, z);
        engine.Fire.Wet(engineFire!, local, new Vector3(clampedRadius), clampedWater);
        return string.Create(CultureInfo.InvariantCulture, $"wet at {x:0.#},{y:0.#},{z:0.#} r={clampedRadius:0.#} {clampedWater:0.##} mm");
    }

    /// <summary>Samples the active session's <c>engine.Fire</c> at a position (burning, skin warmth, flame watts, radiant glare).</summary>
    internal FireSample SampleFire(Vector3 pos)
    {
        ActiveSmokeSpace space = activeSpace();
        if (!space.IsOverworld && space.Session is not null)
        {
            return separateFire is not null && ReferenceEquals(separateFireSession, space.Session)
                ? engine.Fire.Sample(separateFire, pos)
                : default;
        }

        return engineFire is not null ? engine.Fire.Sample(engineFire, frame.ToLocal(pos)) : default;
    }

    internal string SampleReadout(double x, double y, double z)
    {
        ActiveSmokeSpace space = activeSpace();
        bool hasFire = !space.IsOverworld && space.Session is not null
            ? separateFire is not null && ReferenceEquals(separateFireSession, space.Session)
            : engineFire is not null;
        if (!hasFire)
        {
            return "engine.Fire not active";
        }

        FireSample sample = SampleFire(new Vector3((float)x, (float)y, (float)z));
        return string.Create(CultureInfo.InvariantCulture,
            $"burning={sample.Burning} warmth={sample.Warmth:0.0}K flames={sample.Flames:0.0}W/m2 glare={sample.Glare:0.0}W/m2");
    }

    /// <summary>
    /// Casts a compiled Bagua/shipped formula (#10529): schedules its operations on the lazy <c>rusty-chemistry</c>
    /// casting field; each heat, lightning charge, or moisture operation is forwarded to <c>engine.Fire</c> once
    /// <see cref="Caster.Advance"/> lands it at its scheduled time (#12405).
    /// </summary>
    internal string CastFormula(Formula formula, CastTarget target)
    {
        ArgumentNullException.ThrowIfNull(formula);
        return Cast(new FormulaTool(formula, pack), target);
    }

    /// <summary>Casts at a target on the lazy Bagua casting field, loading the target chunk on demand if needed.</summary>
    internal string Cast(ICastTool tool, CastTarget target)
    {
        ArgumentNullException.ThrowIfNull(tool);
        Idle();
        castingActive = true;
        EnsureCastingChunkLoaded(target.Hit);
        if (!field.IsLoaded(target.Hit))
        {
            return string.Create(CultureInfo.InvariantCulture, $"refused: {target.Hit.X},{target.Hit.Y},{target.Hit.Z} is outside the field around the player");
        }

        CastPlan plan = caster.Cast(field, tool, target, CastFeel.Plain);
        return $"{tool.Label} {plan.Summary}";
    }

    /// <summary>Shows one quantity in the Bagua casting overlay, by its id, or nothing for "none".</summary>
    internal string ShowOverlay(string quantity)
    {
        if (quantity == "none")
        {
            overlay.Show(null, 0);
            return "overlay off";
        }

        OverlaySetting? shown = settings.Overlays.FirstOrDefault(entry => entry.Quantity == quantity);
        if (shown is null)
        {
            return $"refused: no overlay for '{quantity}'; overlays: none, {string.Join(", ", settings.Overlays.Select(entry => entry.Quantity))}";
        }

        castingActive = true;
        overlay.Show(shown, pack.Quantity(quantity));
        return $"overlay {shown.Label.ToLowerInvariant()}";
    }

    /// <summary>A cell's material, sky exposure and casting quantities, plus <c>engine.Fire</c> sample.</summary>
    internal string CellReadout(long x, long y, long z)
    {
        Idle();
        string firePart = engineFire is not null
            ? $" fire=[{SampleReadout(x + 0.5, y + 0.5, z + 0.5)}]"
            : "";
        Cell cell = new((int)x, (int)y, (int)z);
        if (!field.IsLoaded(cell))
        {
            BlockId block = (BlockId)terrain.MaterialAt(new VoxelAddress(x, y, z));
            return $"block={block} castingField=idle{firePart}";
        }

        IEnumerable<string> quantities = pack.Quantities.Select((quantity, index) =>
            string.Create(CultureInfo.InvariantCulture, $"{quantity.Id}={field.Quantity(cell, index):0.###}"));
        return $"{pack.Materials[field.MaterialAt(cell)].Id} open={field.IsOpen(cell)} {string.Join(" ", quantities)}{firePart}";
    }

    internal string ChunksReadout()
    {
        Idle();
        if (field.ChunkCount == 0)
        {
            FireReadout fire = engineFire is not null ? engine.Fire.Read(engineFire) : default;
            return string.Create(CultureInfo.InvariantCulture, $"castingField=idle engineFire chunks={fire.Chunks} awake={fire.Awake}");
        }

        return string.Join(" | ", field.LoadedChunks().Select(origin =>
        {
            field.ReadChunkMaterials(origin, chunkMaterials);
            IEnumerable<string> commonest = chunkMaterials.GroupBy(material => material).OrderByDescending(group => group.Count()).Take(3)
                .Select(group => $"{pack.Materials[group.Key].Id}:{group.Count()}");
            return string.Create(CultureInfo.InvariantCulture,
                $"{origin.X},{origin.Y},{origin.Z} {(field.IsActive(origin) ? "awake" : "asleep")} {string.Join(",", commonest)}");
        }));
    }

    internal string ChangesReadout()
    {
        Idle();
        if (field.ChunkCount == 0)
        {
            return "castingField=idle (no Bagua casts or overlay active)";
        }

        if (changesFrom is not (long fromStep, Dictionary<Cell, float[]> kept))
        {
            changesFrom = (field.StepIndex, field.LoadedChunks().ToDictionary(origin => origin, Snapshot));
            return $"kept {field.ChunkCount} chunks at step {field.StepIndex}; call again to compare";
        }

        changesFrom = null;
        List<string> lines = [string.Create(CultureInfo.InvariantCulture, $"steps={field.StepIndex - fromStep}")];
        foreach (Cell origin in field.LoadedChunks().Where(field.IsActive))
        {
            if (!kept.TryGetValue(origin, out float[]? before))
            {
                continue;
            }

            float[] after = Snapshot(origin);
            IEnumerable<string> largest = pack.Quantities.Select((quantity, index) =>
            {
                int at = 0;
                float most = 0f;
                for (int cell = 0; cell < CellsPerChunk; cell++)
                {
                    float change = Math.Abs(after[(index * CellsPerChunk) + cell] - before[(index * CellsPerChunk) + cell]);
                    if (change > most)
                    {
                        (most, at) = (change, cell);
                    }
                }

                Cell where = origin.Offset(at % ChemistryField.ChunkSize, at / ChemistryField.ChunkSize % ChemistryField.ChunkSize,
                    at / (ChemistryField.ChunkSize * ChemistryField.ChunkSize));
                return string.Create(CultureInfo.InvariantCulture,
                    $"{quantity.Id}={most:g3}@{where.X},{where.Y},{where.Z}:{pack.Materials[field.MaterialAt(where)].Id}");
            });
            lines.Add($"{origin.X},{origin.Y},{origin.Z} {string.Join(" ", largest)}");
        }

        return string.Join(" | ", lines);
    }

    internal string Readout()
    {
        Idle();
        ActiveSmokeSpace space = activeSpace();
        bool inSeparate = !space.IsOverworld && space.Session is not null;
        Fire? reportedFire = inSeparate
            ? (separateFire is not null && ReferenceEquals(separateFireSession, space.Session) ? separateFire : null)
            : engineFire;
        FireReadout fire = reportedFire is not null ? engine.Fire.Read(reportedFire) : default;
        string spaceTag = inSeparate ? "separate" : "overworld";
        return string.Create(CultureInfo.InvariantCulture,
            $"fire space={spaceTag} burning={fire.Burning} mw={fire.Watts / 1e6:0.00} caught={fire.Caught} burnt={fire.Burnt} steam={fire.Steam:0.0}g fireStepUs={fire.StepMicroseconds} fireLoad={fire.Load:P1} fireChunks={fire.Chunks} fireAwake={fire.Awake} atRest={fire.AtRest} pace={firePace.ToString().ToLowerInvariant()} ") +
            string.Create(CultureInfo.InvariantCulture,
            $"updateMs={updateMilliseconds:0.00} updateWorst={worstUpdateMilliseconds:0.00} worstFire={worstPart[(int)UpdatePart.Fire]:0.00} worstLook={worstPart[(int)UpdatePart.Look]:0.00} worstWrite={worstPart[(int)UpdatePart.Write]:0.00} ") +
            look.Readout() + " " + castLook.Readout() + " " +
            string.Create(CultureInfo.InvariantCulture,
            $"written={written} waiting={waiting.Count} dropped={dropped} refused={refused} overlay={terrain.OverlayEntries}/{TerrainConstants.MaximumOverlayEntries} ") +
            string.Create(CultureInfo.InvariantCulture,
            $"keepFree={settings.Budget.KeepFreeEntries} writable={WriteBack.Allowed(terrain.OverlayEntries, TerrainConstants.MaximumOverlayEntries, settings.Budget)} lastRefusal={lastRefusal} ") +
            string.Create(CultureInfo.InvariantCulture,
            $"casting={(castingActive ? "active" : "idle")} castingChunks={field.ChunkCount} castingActive={field.ActiveChunkCount} castingStepMs={castStepMilliseconds:0.00} pending={caster.Pending} shown={overlay.Shown?.Quantity ?? "none"} shownMeshes={overlay.Drawn.Meshes} shownCubes={overlay.Drawn.Cubes} ") +
            scars.Readout();
    }

    internal string AmbientReadout()
    {
        Idle();
        if (appliedFireWeather is not WorldFireWeather fw)
        {
            return "not read yet";
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"wind=({fw.Wind.X:0.00},{fw.Wind.Z:0.00})m/s rain={fw.RainMmPerHour:0.0}mm/h snow={fw.SnowCover:0.00} effectiveRain={fw.EffectiveRainMmPerHour:0.0}mm/h pace={firePace.ToString().ToLowerInvariant()}");
    }

    private void UpdateOnThread(ProductStep step)
    {
        Array.Clear(lastPart);
        lastLoads.Clear();
        fireTimeSeconds += step.ElapsedSeconds;
        if (away())
        {
            Idle();
            playerGroundMoisture = 0f;
            look.Hide();
            overlay.Hide();
            castLook.Hide();
            UpdateSeparateFire(step.ElapsedSeconds);
            return;
        }

        if (separateFire is not null)
        {
            DisposeSeparateFire();
        }

        Vector3 player = playerWorld();
        sinceFireWeather += step.ElapsedSeconds;
        sinceWrite += step.ElapsedSeconds;

        // 1. Engine fire: bind session, answer OpenGround tiles, sync weather/snow, expire torches, read changes.
        long mark = Stopwatch.GetTimestamp();
        if (EnsureFire())
        {
            FeedWantedGround();
            if (appliedFireWeather is null || sinceFireWeather >= settings.Ambient.RefreshSeconds)
            {
                sinceFireWeather = 0;
                SyncFireWeather(player, force: false);
            }

            ExpireTorches();
            ReadOnlyMemory<FireChange> changes = engine.Fire.ReadChanges(engineFire!);
            if (!changes.IsEmpty)
            {
                look.Observe(changes, player);
                foreach ((VoxelAddress Cell, FireWriteBackRule Rule) entry in FireWriteBack.Wanted(changes))
                {
                    waiting.Enqueue(entry);
                    if (waiting.Count > MostWaiting)
                    {
                        waiting.Dequeue();
                        dropped++;
                    }
                }
            }
        }
        Part(UpdatePart.Fire, ref mark);

        // 2. Presentation (GPU FirePresentation + decals + scars + cast flares).
        look.Tick(step.ElapsedSeconds);
        castLook.Tick(step.ElapsedSeconds);
        scars.Update(step.ElapsedSeconds, weather.Hours, player);
        Part(UpdatePart.Look, ref mark);

        // 3. Budgeted terrain write-back from engine.Fire changes.
        if (sinceWrite >= settings.Budget.WriteSeconds)
        {
            sinceWrite = 0;
            Write();
        }
        Part(UpdatePart.Write, ref mark);

        // 4. Lazy Bagua casting field (0 work when no cast or quantity overlay is active).
        if (!castingActive && overlay.Shown is null)
        {
            playerGroundMoisture = 0f;
            return;
        }

        UpdateCastingField(step, player);
    }

    private void UpdateCastingField(ProductStep step, Vector3 player)
    {
        owed += step.ElapsedSeconds;
        sinceCastAmbient += step.ElapsedSeconds;
        if (handoff.Running)
        {
            return;
        }

        long mark = Stopwatch.GetTimestamp();
        TakeCastResult();
        Part(UpdatePart.Take, ref mark);

        // Automatically release the casting field once casts finish, watched marks clear, and no overlay is shown.
        if (overlay.Shown is null && caster.Pending == 0 && !watch.Watching && field.ActiveChunkCount == 0)
        {
            foreach (Cell chunk in field.LoadedChunks().ToList())
            {
                field.UnloadChunk(chunk);
            }

            castingActive = false;
            playerGroundMoisture = 0f;
            owed = 0;
            return;
        }

        FollowCastingWindow(player);
        Part(UpdatePart.Follow, ref mark);
        if (appliedCastAmbient is null || sinceCastAmbient >= settings.Ambient.RefreshSeconds)
        {
            sinceCastAmbient = 0;
            SyncCastAmbient(player);
        }

        Cell underFeet = GroundCellUnderFeet(playerFeet());
        playerGroundMoisture = field.IsLoaded(underFeet) ? field.Quantity(underFeet, moistureQuantity) : 0f;
        overlay.Refresh(field);
        Part(UpdatePart.Overlay, ref mark);

        int steps = Math.Min((int)(owed / settings.Field.StepSeconds), settings.Field.StepsPerUpdate);
        owed = Math.Min(owed - (steps * settings.Field.StepSeconds), settings.Field.StepSeconds);
        if (steps > 0)
        {
            ChemistryField stepping = field;
            handoff.Start(() => RunCastSteps(stepping, steps));
            if (inline)
            {
                handoff.Wait();
                TakeCastResult();
            }
        }
    }

    private bool EnsureFire()
    {
        SpatialSession? active = terrain.ActiveSession;
        if (active is null)
        {
            return false;
        }

        if (engineFire is not null && ReferenceEquals(fireSession, active))
        {
            look.Bind(engineFire, active);
            return true;
        }

        DisposeEngineFire();
        fireSession = active;
        engineFire = engine.Fire.Create(new FireCreateRequest(active) with
        {
            Seed = terrain.Recipe.Configuration.Seed,
            OpenGround = true,
        });
        engine.Fire.SetMatters(engineFire, WorldFireMatters.For(firePace));
        appliedFireWeather = null;
        look.Bind(engineFire, active);
        SyncFireWeather(playerWorld(), force: true);
        SessionFireChanged?.Invoke(active, engineFire);
        return true;
    }

    private void DisposeEngineFire()
    {
        activeTorches.Clear();
        appliedFireWeather = null;
        SpatialSession? previousSession = fireSession;
        fireSession = null;
        if (engineFire is not null)
        {
            engine.Fire.SetPlaces(engineFire);
            look.Hide();
            engineFire.Dispose();
            engineFire = null;
            if (previousSession is not null)
            {
                SessionFireChanged?.Invoke(previousSession, null);
            }
        }
    }

    private bool EnsureSeparateFire(ActiveSmokeSpace space)
    {
        if (space.IsOverworld || space.Session is null)
        {
            return false;
        }

        if (separateFire is not null && ReferenceEquals(separateFireSession, space.Session))
        {
            separateFireRefresh = space.RefreshVisuals;
            return true;
        }

        DisposeSeparateFire();
        separateFireSession = space.Session;
        separateFireRefresh = space.RefreshVisuals;
        separateFire = engine.Fire.Create(new FireCreateRequest(space.Session) with
        {
            Seed = terrain.Recipe.Configuration.Seed,
            OpenGround = false,
        });
        engine.Fire.SetMatters(separateFire, WorldFireMatters.For(firePace));
        float voxelSize = (float)(space.VoxelSize > 0.01 ? space.VoxelSize : TerrainConstants.VoxelSize);
        separateFirePresentation = new FirePresentation(engine, separateFire, new FireLook
        {
            Open = false,
            FirstId = ProductIds.SeparateFirePresentationBase,
            Lamps = SeparateFireLamps,
            ShadowedLamps = SeparateFireShadowedLamps,
            LampReach = SeparateFireLampReach,
            Height = SeparateFireHeight,
            Session = space.Session,
            VoxelSize = voxelSize,
        }, SeparateFirePresentationSeed);
        SessionFireChanged?.Invoke(space.Session, separateFire);
        return true;
    }

    private void DisposeSeparateFire()
    {
        separateTorches.Clear();
        separateFirePresentation?.Dispose();
        separateFirePresentation = null;
        SpatialSession? previousSession = separateFireSession;
        separateFireSession = null;
        separateFireRefresh = null;
        if (separateFire is not null)
        {
            engine.Fire.SetPlaces(separateFire);
            separateFire.Dispose();
            separateFire = null;
            if (previousSession is not null)
            {
                SessionFireChanged?.Invoke(previousSession, null);
            }
        }
    }

    private void UpdateSeparateFire(double elapsed)
    {
        if (separateFire is null)
        {
            return;
        }

        ActiveSmokeSpace space = activeSpace();
        if (space.IsOverworld || space.Session is null || !ReferenceEquals(space.Session, separateFireSession))
        {
            DisposeSeparateFire();
            return;
        }

        for (int index = separateTorches.Count - 1; index >= 0; index--)
        {
            if (fireTimeSeconds >= separateTorches[index].ExpiresAt)
            {
                engine.Fire.RemoveTorch(separateFire, separateTorches[index].Id);
                separateTorches.RemoveAt(index);
            }
        }

        ReadOnlyMemory<FireChange> changes = engine.Fire.ReadChanges(separateFire);
        if (!changes.IsEmpty)
        {
            List<VoxelEdit> edits = [];
            changes.AddEdits(edits);
            if (edits.Count > 0)
            {
                engine.Voxel.ApplyEdits(new VoxelEditTransaction(separateFireSession!, edits.ToArray()));
                separateFireRefresh?.Invoke();
            }
        }

        if (elapsed > 0d)
        {
            separateFirePresentation?.Update((float)elapsed);
        }
    }

    private void HoldSeparateTorch(Vector3 sessionPosition, float watts, double durationSeconds)
    {
        if (separateFire is null)
        {
            return;
        }

        ulong id = nextTorchId++;
        engine.Fire.SetTorch(separateFire, id, sessionPosition, watts);
        separateTorches.Add(new ActiveTorch(id, sessionPosition, fireTimeSeconds + durationSeconds));
    }

    /// <summary>
    /// Answers <c>engine.Fire.ReadWanted</c> for open-ground tiles. Inside resident voxel chunks, <c>engine.Fire</c> reads
    /// <see cref="TerrainWorld"/>'s solid voxels directly, so resident tiles hand back a sub-surface placeholder in microseconds
    /// without per-column recipe sampling; tiles outside resident chunks supply real recipe heights, water beds, and grass cover.
    /// </summary>
    private void FeedWantedGround()
    {
        ReadOnlyMemory<FireTile> wanted = engine.Fire.ReadWanted(engineFire!);
        if (wanted.IsEmpty)
        {
            return;
        }

        bool snowBlanketed = snowCover() >= WorldFireWeather.SnowBareCoverThreshold;
        long originY = frame.Origin.Y;
        int recipeSampled = 0;
        foreach (FireTile tile in wanted.Span)
        {
            long baseX = (long)tile.X * TileSide;
            long baseZ = (long)tile.Z * TileSide;
            SurfaceBand band = Band(tile.X, tile.Z);
            if (terrain.IsResident(new VoxelAddress(baseX + (TileSide / 2), band.Low, baseZ + (TileSide / 2))))
            {
                // Resident voxel chunks already supply every ground, tree, and house voxel directly in session.
                float below = (float)(band.Low - 4L - originY);
                Array.Fill(tileHeights, below);
                engine.Fire.SetGround(new FireGroundRequest(engineFire!, tile, tileHeights, ResidentTileSlot, ReadOnlyMemory<uint>.Empty));
                continue;
            }

            if (recipeSampled >= MaxRecipeTilesPerUpdate)
            {
                continue;
            }

            recipeSampled++;
            for (int j = 0; j < TileSide; j++)
            {
                long worldZ = baseZ + j;
                for (int i = 0; i < TileSide; i++)
                {
                    long worldX = baseX + i;
                    int index = (j * TileSide) + i;
                    long surfaceY = terrain.Recipe.SurfaceAt(worldX, worldZ);
                    tileHeights[index] = (float)(surfaceY + 1L - originY);
                    Water.WaterSample water = terrain.Water.Sample(worldX, worldZ);
                    if (water.Wet && !water.Ice && surfaceY < water.Top)
                    {
                        tileSlots[index] = (uint)BlockId.Sand;
                        tileCovers[index] = FireConvenience.Bare;
                        continue;
                    }

                    BlockId surfaceBlock = (BlockId)terrain.MaterialAt(new VoxelAddress(worldX, surfaceY, worldZ));
                    tileSlots[index] = (uint)BlockId.Dirt;
                    tileCovers[index] = !snowBlanketed && WorldFireMatters.IsFlammableCover(surfaceBlock)
                        ? (uint)surfaceBlock
                        : FireConvenience.Bare;
                }
            }

            engine.Fire.SetGround(new FireGroundRequest(engineFire!, tile, tileHeights, tileSlots, tileCovers));
        }
    }

    private static readonly uint[] ResidentTileSlot = [(uint)BlockId.Dirt];

    private void SyncFireWeather(Vector3 player, bool force)
    {
        if (engineFire is null)
        {
            return;
        }

        EnvironmentChannels channels = weather.LocalChannels;
        WorldFireWeather next = WorldFireWeather.From(channels.Wind, channels.Precipitation, weather.Field.Flow(player.X, player.Z),
            snowCover(), windOverride);
        if (!force && appliedFireWeather is WorldFireWeather last && !next.Differs(last))
        {
            return;
        }

        float previousSnow = appliedFireWeather?.SnowCover ?? 0f;
        engine.Fire.SetWeather(engineFire, next.Wind, next.EffectiveRainMmPerHour);
        appliedFireWeather = next;

        // If snow cover just arrived over an active open fire (e.g. storm accumulation or craft.snow.lay), wet open-sky spots so snow damps it promptly.
        if (previousSnow < WorldFireWeather.SnowDampThreshold && next.SnowCover >= WorldFireWeather.SnowDampThreshold)
        {
            ReadOnlySpan<FireSpot> spots = engine.Fire.ReadBurning(engineFire).Span;
            int step = Math.Max(1, spots.Length / 16);
            for (int index = 0; index < spots.Length; index += step)
            {
                Vector3 localPos = spots[index].Position;
                Vector3 worldPos = frame.ToWorld(localPos);
                if (!HasSolidRoofAbove((long)Math.Floor(worldPos.X), (long)Math.Floor(worldPos.Y), (long)Math.Floor(worldPos.Z)))
                {
                    engine.Fire.Wet(engineFire, localPos, SnowWetHalf, SnowArrivalWetMm * next.SnowCover);
                }
            }
        }
    }

    internal bool HasSolidRoofAbove(long x, long y, long z)
    {
        for (long up = 1; up <= 10; up++)
        {
            ushort slot = terrain.MaterialAt(new VoxelAddress(x, y + up, z));
            if (slot != (ushort)BlockId.Air && slot != (ushort)BlockId.TreeCore && slot != (ushort)BlockId.Water)
            {
                return true;
            }
        }

        return false;
    }

    private void HoldTorch(Vector3 worldPosition, float watts, double durationSeconds)
    {
        if (engineFire is null)
        {
            return;
        }

        ulong id = nextTorchId++;
        engine.Fire.SetTorch(engineFire, id, frame.ToLocal(worldPosition), watts);
        activeTorches.Add(new ActiveTorch(id, worldPosition, fireTimeSeconds + durationSeconds));
    }

    private void ExpireTorches()
    {
        if (engineFire is null || activeTorches.Count == 0)
        {
            return;
        }

        for (int index = activeTorches.Count - 1; index >= 0; index--)
        {
            if (fireTimeSeconds >= activeTorches[index].ExpiresAt)
            {
                engine.Fire.RemoveTorch(engineFire, activeTorches[index].Id);
                activeTorches.RemoveAt(index);
            }
        }
    }

    private void ApplyLandedCastFire(CastOperation operation)
    {
        if (CastFireBridge.FromLanded(operation, heatQuantity, moistureQuantity, chargeQuantity) is not CastFireEffect effect)
        {
            return;
        }

        if (!EnsureFire())
        {
            return;
        }

        switch (effect.Kind)
        {
            case CastFireEffectKind.TorchAndFlare:
                HoldTorch(effect.WorldPosition, effect.TorchWatts, effect.TorchSeconds);
                engine.Fire.Flare(engineFire!, frame.ToLocal(effect.WorldPosition), effect.HalfExtents, effect.EnergyOrWater);
                break;
            case CastFireEffectKind.Flare:
                engine.Fire.Flare(engineFire!, frame.ToLocal(effect.WorldPosition), effect.HalfExtents, effect.EnergyOrWater);
                break;
            case CastFireEffectKind.Wet:
                engine.Fire.Wet(engineFire!, frame.ToLocal(effect.WorldPosition), effect.HalfExtents, effect.EnergyOrWater);
                break;
        }
    }

    private long TopSolidY(long cellX, long cellZ)
    {
        long surface = terrain.Recipe.SurfaceAt(cellX, cellZ);
        for (long y = surface + IgniteSearchAbove; y >= surface - IgniteSearchBelow; y--)
        {
            ushort slot = terrain.MaterialAt(new VoxelAddress(cellX, y, cellZ));
            if (slot != (ushort)BlockId.Air && slot != (ushort)BlockId.Water)
            {
                return y;
            }
        }

        return surface;
    }

    private CastStepResult RunCastSteps(ChemistryField stepping, int steps)
    {
        long began = Stopwatch.GetTimestamp();
        List<CastOperation> landedForFire = [];
        for (int index = 0; index < steps; index++)
        {
            int before = watch.Landed.Count;
            caster.Advance(stepping, settings.Field.StepSeconds, watch.Landed);
            for (int landedIndex = before; landedIndex < watch.Landed.Count; landedIndex++)
            {
                landedForFire.Add(watch.Landed[landedIndex]);
            }

            stepping.Step();
            watch.Stepped(stepping, caster.Now);
        }

        CastSeen seen = watch.Take(stepping, caster.Now);
        double milliseconds = Stopwatch.GetElapsedTime(began).TotalMilliseconds / steps;
        return new CastStepResult(seen, landedForFire, milliseconds);
    }

    private void TakeCastResult()
    {
        if (!handoff.TryTake(out CastStepResult result))
        {
            return;
        }

        castStepMilliseconds = (castStepMilliseconds * StepCostKept) + (result.Milliseconds * (1d - StepCostKept));
        castLook.Show(result.Seen);
        foreach (CastOperation operation in result.Landed)
        {
            ApplyLandedCastFire(operation);
        }
    }

    private void Idle() => handoff.Wait();

    private void Part(UpdatePart part, ref long mark)
    {
        long now = Stopwatch.GetTimestamp();
        lastPart[(int)part] = Stopwatch.GetElapsedTime(mark, now).TotalMilliseconds;
        worstPart[(int)part] = Math.Max(worstPart[(int)part] * WorstUpdateKept, lastPart[(int)part]);
        mark = now;
    }

    private ChemistryField NewField() => new(pack, new ChemistryFieldSettings(pack.Materials[blocks.Air].Id, settings.Field.StepSeconds,
        terrain.Recipe.Configuration.Seed));

    private void EnsureCastingChunkLoaded(Cell hit)
    {
        const int Size = ChemistryField.ChunkSize;
        Cell origin = new((hit.X >> ChunkShift) * Size, (hit.Y >> ChunkShift) * Size, (hit.Z >> ChunkShift) * Size);
        if (!field.IsLoaded(origin))
        {
            LoadCastingChunk(origin, allowCellFallback: true);
        }

        // Also ensure the chunk directly above is loaded so "above" casts and rising smoke/gusts work immediately.
        Cell above = origin.Offset(0, Size, 0);
        if (!field.IsLoaded(above))
        {
            LoadCastingChunk(above, allowCellFallback: true);
        }
    }

    private void FollowCastingWindow(Vector3 player)
    {
        (int columnX, int columnZ) = FieldWindow.ColumnOf(player);
        List<Cell> wanted = FieldWindow.Around(columnX, columnZ, settings.Field.ReachChunks, Band);
        HashSet<Cell> keep = [.. wanted];
        foreach (Cell chunk in field.LoadedChunks().ToList())
        {
            if (!keep.Contains(chunk))
            {
                field.UnloadChunk(chunk);
            }
        }

        int loads = loadDeferral.Runs() ? 0 : settings.Field.LoadsPerUpdate;
        foreach (Cell chunk in wanted)
        {
            if (loads >= settings.Field.LoadsPerUpdate)
            {
                break;
            }

            if (!field.IsLoaded(chunk))
            {
                long loading = Stopwatch.GetTimestamp();
                bool? whole = LoadCastingChunk(chunk, allowCellFallback: false);
                lastLoads.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{(whole switch { true => "whole", false => "cells", null => "pending" })}={Stopwatch.GetElapsedTime(loading).TotalMilliseconds:F1}"));
                loads++;
            }
        }
    }

    private SurfaceBand Band(int columnX, int columnZ)
    {
        if (bands.TryGetValue((columnX, columnZ), out SurfaceBand band))
        {
            return band;
        }

        if (bands.Count >= MostBands)
        {
            bands.Clear();
        }

        (long low, long high) = terrain.SurfaceBand(columnX, columnZ);
        return bands[(columnX, columnZ)] = new SurfaceBand(low, high);
    }

    private bool? LoadCastingChunk(Cell origin, bool allowCellFallback)
    {
        const int Size = ChemistryField.ChunkSize;
        bool whole = terrain.TryReadChunkMaterials(
            new TerrainChunkAddress(origin.X >> ChunkShift, origin.Y >> ChunkShift, origin.Z >> ChunkShift), chunkBlocks, out bool pending);
        if (pending && !allowCellFallback)
        {
            return null;
        }

        for (int z = 0; z < Size; z++)
        {
            for (int x = 0; x < Size; x++)
            {
                long worldX = origin.X + x, worldZ = origin.Z + z;
                double? top = null;
                bool sampled = false;
                for (int y = 0; y < Size; y++)
                {
                    long worldY = origin.Y + y;
                    int index = x + (y * Size) + (z * Size * Size);
                    ushort block = whole ? chunkBlocks[index] : terrain.MaterialAt(new VoxelAddress(worldX, worldY, worldZ));
                    if (!sampled && blocks.MaterialOf(block) == blocks.Air)
                    {
                        Water.WaterSample water = terrain.Water.Sample(worldX, worldZ);
                        top = water.Wet && !water.Ice ? water.Top : null;
                        sampled = true;
                    }

                    chunkMaterials[index] = blocks.CellMaterial(block, worldY, top);
                }
            }
        }

        field.LoadChunk(origin, chunkMaterials);
        for (int z = 0; z < Size; z++)
        {
            for (int x = 0; x < Size; x++)
            {
                field.MarkOpenColumn(origin.X + x, origin.Z + z);
            }
        }

        return whole;
    }

    private void SyncCastAmbient(Vector3 player)
    {
        EnvironmentChannels channels = weather.LocalChannels;
        ChemistryAmbient ambient = ChemistryAmbient.From(channels.Cold, channels.Wind, channels.Precipitation, weather.Field.Flow(player.X, player.Z),
            snowCover(), settings.Ambient);
        if (appliedCastAmbient is ChemistryAmbient last && !ambient.Differs(last))
        {
            return;
        }

        field.SetAmbient(pack.Quantity("heat"), ambient.Heat);
        field.Drift = ambient.Drift;
        field.SetModulator("rain", ambient.Rain);
        field.SetModulator("snow", ambient.Snow);
        appliedCastAmbient = ambient;
    }

    /// <summary>Writes waiting burnt cells from <c>engine.Fire</c> into <see cref="TerrainWorld"/> within the overlay reserve.</summary>
    private void Write()
    {
        int allowed = WriteBack.Allowed(terrain.OverlayEntries, TerrainConstants.MaximumOverlayEntries, settings.Budget);
        if (waiting.Count == 0 || allowed == 0)
        {
            return;
        }

        Dictionary<BlockId, List<VoxelAddress>> chosen = FireWriteBack.Choose(waiting.Take(allowed), terrain.MaterialAt, allowed, out int consumed, terrain.IsResident);
        for (int index = 0; index < consumed; index++)
        {
            waiting.Dequeue();
        }

        foreach ((BlockId block, List<VoxelAddress> cells) in chosen)
        {
            TerrainEditKind kind = block == BlockId.Air ? TerrainEditKind.Clear : TerrainEditKind.Set;
            TerrainWorldEditResult result = terrain.TryEditCells(cells, kind, (ushort)block);
            if (result is TerrainWorldEditApplied)
            {
                written += cells.Count;
                if (block == scars.Block)
                {
                    scars.Burnt(cells, weather.Hours);
                }
            }
            else
            {
                refused += cells.Count;
                lastRefusal = TerrainWorldEditResult.Format(result);
            }
        }
    }

    private void Reload(IReadOnlyList<TerrainVoxelEdit> edits)
    {
        if (!castingActive && field.ChunkCount == 0)
        {
            return;
        }

        Idle();
        long mark = Stopwatch.GetTimestamp();
        foreach (TerrainVoxelEdit edit in edits)
        {
            Cell cell = new((int)edit.Address.X, (int)edit.Address.Y, (int)edit.Address.Z);
            if (!field.IsLoaded(cell))
            {
                continue;
            }

            Water.WaterSample water = terrain.Water.Sample(edit.Address.X, edit.Address.Z);
            field.Load(cell, blocks.CellMaterial(edit.Material, edit.Address.Y, water.Wet && !water.Ice ? water.Top : null));
            field.MarkOpenColumn(cell.X, cell.Z);
        }

        Part(UpdatePart.Reload, ref mark);
    }

    private float[] Snapshot(Cell origin)
    {
        float[] values = new float[pack.Quantities.Length * CellsPerChunk];
        for (int quantity = 0; quantity < pack.Quantities.Length; quantity++)
        {
            field.ReadChunk(origin, quantity, values.AsSpan(quantity * CellsPerChunk, CellsPerChunk));
        }

        return values;
    }

    private sealed class TerrainScarSurface(TerrainWorld terrain) : IScarTerrain
    {
        public IEnumerable<VoxelAddress> EditedTo(ushort material) => terrain.EditedTo(material);

        public bool IsResident(VoxelAddress cell) => terrain.IsResident(cell);

        public ushort GeneratedAt(VoxelAddress cell) => terrain.GeneratedAt(cell);

        public bool TrySetCells(IReadOnlyList<VoxelAddress> cells, ushort material, out string? refusal)
        {
            TerrainWorldEditResult result = terrain.TryEditCells(cells, TerrainEditKind.Set, material);
            if (result is TerrainWorldEditApplied)
            {
                refusal = null;
                return true;
            }

            refusal = TerrainWorldEditResult.Format(result);
            return false;
        }
    }
}
