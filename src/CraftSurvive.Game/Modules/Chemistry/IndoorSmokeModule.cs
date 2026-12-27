using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Chemistry;

/// <summary>Active spatial session context for <see cref="IndoorSmokeModule"/> (overworld, overworld cave, or separate dungeon/cave).</summary>
internal readonly record struct ActiveSmokeSpace(
    SpatialSession? Session,
    bool IsOverworld,
    bool IsUnderground,
    double VoxelSize,
    (Vector3 Min, Vector3 Max)? Bounds,
    Action? RefreshVisuals = null);

/// <summary>
/// Owns indoor house and cave smoke on <c>engine.VoxelPlace</c> + <c>engine.Smoke</c> (#12339):
/// <list type="bullet">
/// <item><b>Zero idle cost:</b> allocates no <c>VoxelPlace</c> boxes, fog regions, or drift emitters until an indoor fire,
/// smoke source, smoke puff, or explicit place request runs, and automatically reclaims resting auto-created places;</item>
/// <item><b>Overworld houses &amp; enclosures:</b> detects burning structural blocks (<see cref="BlockId.Planks"/>,
/// <see cref="BlockId.Log"/>, <see cref="BlockId.Glass"/>) on <c>engine.Fire</c>, creates bounded places with outdoor margin,
/// syncs <c>engine.Fire.SetPlaces</c>, feeds <see cref="WeatherModule"/> wind/warmth/rain via <c>VoxelPlace.SetWeather</c>,
/// and drives <see cref="SmokePresentation"/> so smoke exiting doorways and roof holes drifts on the wind;</item>
/// <item><b>Active caves &amp; dungeons:</b> supports bounded <c>VoxelPlace</c> + <c>engine.Smoke</c> inside both overworld caves
/// and separate-space <c>DungeonSpace</c> sessions, disposing dungeon places before their session closes;</item>
/// <item><b>Gameplay &amp; #12436 hooks:</b> exposes <see cref="PuffSmoke"/>, <see cref="SetSmokeSource"/>,
/// <see cref="RemoveSmokeSource"/>, and eye-height / line-of-sight visibility queries (<see cref="SamplePlayerEyes"/>,
/// <see cref="VisibilityThroughSmoke"/>).</item>
/// </list>
/// </summary>
internal sealed class IndoorSmokeModule : IProductModule, IDisposable
{
    private const double StepCostKept = 0.9;
    private const double WorstUpdateKept = 0.995;
    private const int MaxFireSpotsPerScan = 96;
    private const float MinVisibility = 0f;
    private const float FullVisibility = 1f;

    private static readonly (long X, long Y, long Z)[] FaceNeighbours =
    [
        (0, 0, 0),
        (1, 0, 0),
        (-1, 0, 0),
        (0, 1, 0),
        (0, -1, 0),
        (0, 0, 1),
        (0, 0, -1),
    ];

    private sealed class ActiveSmokePlace
    {
        internal required int Slot { get; init; }
        internal required uint FogRegionId { get; init; }
        internal required ulong PresentationId { get; init; }
        internal required SpatialSession Session { get; init; }
        internal required bool IsOverworld { get; init; }
        internal required bool IsUnderground { get; init; }
        internal required double VoxelSize { get; init; }
        internal required IndoorSmokeBox Box { get; init; }
        internal required VoxelPlace Place { get; init; }
        internal SmokePresentation? Drift { get; set; }
        internal HashSet<ulong> SourceIds { get; } = [];
        internal bool Pinned { get; set; }
        internal double CreatedAtSeconds { get; init; }
        internal double IdleSeconds { get; set; }
        internal IndoorSmokeWeather? AppliedWeather { get; set; }
    }

    private readonly IEngineContext engine;
    private readonly TerrainWorld terrain;
    private readonly WeatherModule weather;
    private readonly WorldFrame frame;
    private readonly ChemistryModule chemistry;
    private readonly Func<ActiveSmokeSpace> activeSpace;
    private readonly Func<Vector3> playerEyePos;
    private readonly Func<Vector3> playerForward;
    private readonly Action<bool> smokeFogVolumes;

    private readonly List<ActiveSmokePlace> places = [];
    private readonly bool[] usedSlots = new bool[IndoorSmokeDefaults.MaxActivePlaces];
    private ulong nextSourceId = 1;
    private double simTimeSeconds;
    private double sinceFireScan;
    private double sinceWeatherSync;
    private double updateMilliseconds;
    private double worstUpdateMilliseconds;
    private int rebaseCount;
    private bool fogVolumesSignalled;
    private bool disposed;

    internal IndoorSmokeModule(
        IEngineContext engine,
        TerrainWorld terrain,
        WeatherModule weather,
        WorldFrame frame,
        ChemistryModule chemistry,
        Func<ActiveSmokeSpace> activeSpace,
        Func<Vector3> playerEyePos,
        Func<Vector3> playerForward,
        Action<bool> smokeFogVolumes)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        this.weather = weather ?? throw new ArgumentNullException(nameof(weather));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.chemistry = chemistry ?? throw new ArgumentNullException(nameof(chemistry));
        this.activeSpace = activeSpace ?? throw new ArgumentNullException(nameof(activeSpace));
        this.playerEyePos = playerEyePos ?? throw new ArgumentNullException(nameof(playerEyePos));
        this.playerForward = playerForward ?? throw new ArgumentNullException(nameof(playerForward));
        this.smokeFogVolumes = smokeFogVolumes ?? throw new ArgumentNullException(nameof(smokeFogVolumes));

        this.frame.Rebased += OnRebased;
        this.chemistry.SessionFireChanged += OnSessionFireChanged;
    }

    /// <summary>Number of currently active <c>VoxelPlace</c> smoke boxes (0 when idle).</summary>
    internal int ActivePlaceCount => places.Count;

    /// <summary>Number of overworld <see cref="WorldFrame.Rebased"/> events handled cleanly.</summary>
    internal int RebaseCount => rebaseCount;

    /// <summary>Latest eye-height smoke density in g/m^3 (0 when idle or outside any active place).</summary>
    internal float EyeSmokeGramsPerCubicMetre => SamplePlayerEyes().Smoke;

    /// <summary>Latest eye-height air warmth over ambient in K (0 when idle or outside any active place).</summary>
    internal float EyeWarmthKelvin => SamplePlayerEyes().Warmth;

    /// <summary>Latest eye-height visible steam density in g/m^3 (0 when idle or outside any active place).</summary>
    internal float EyeSteamGramsPerCubicMetre => SamplePlayerEyes().Steam;

    /// <summary>Latest eye-height air draught vector in m/s (<see cref="Vector3.Zero"/> when idle).</summary>
    internal Vector3 EyeDraughtMetresPerSecond => SamplePlayerEyes().Flow;

    public void Start()
    {
        // Zero idle cost: nothing is allocated until smoke or indoor fire becomes active.
    }

    public void Update(ProductStep step)
    {
        if (disposed)
        {
            return;
        }

        long began = Stopwatch.GetTimestamp();
        double elapsed = step.ElapsedSeconds;
        simTimeSeconds += elapsed;
        sinceFireScan += elapsed;
        sinceWeatherSync += elapsed;

        ActiveSmokeSpace space = activeSpace();

        // 1. Dispose any places bound to a session that is no longer active (e.g. left dungeon/cave or terrain reset).
        PruneStaleSessionPlaces(space.Session);

        // 2. Automatic fire-to-smoke coupling: bind a bounded VoxelPlace when engine.Fire burns structural blocks
        //    in the overworld OR any fire in a separate cave/dungeon session (#12339).
        if (space.Session is not null && sinceFireScan >= IndoorSmokeDefaults.FireScanSeconds)
        {
            sinceFireScan = 0d;
            if (space.IsOverworld)
            {
                ScanOverworldStructuralFires(space);
            }
            else
            {
                ScanSeparateSpaceFires(space);
            }
        }

        // 3. Fast idle exit when zero places are live.
        if (places.Count == 0)
        {
            SyncFogVolumeSignal();
            RecordUpdateCost(began);
            return;
        }

        // 4. Refresh overworld weather, step exterior drift presentation, and reclaim idle auto-created places.
        bool refreshWeather = sinceWeatherSync >= IndoorSmokeDefaults.WeatherRefreshSeconds;
        if (refreshWeather)
        {
            sinceWeatherSync = 0d;
        }

        IndoorSmokeWeather? currentOverworldWeather = null;
        if (space.IsOverworld && places.Any(p => p.IsOverworld))
        {
            currentOverworldWeather = ReadOverworldWeather();
        }

        bool placesChanged = false;
        for (int index = places.Count - 1; index >= 0; index--)
        {
            ActiveSmokePlace entry = places[index];
            if (entry.IsOverworld && currentOverworldWeather is IndoorSmokeWeather ow)
            {
                if (refreshWeather || entry.AppliedWeather is null || ow.Differs(entry.AppliedWeather.Value))
                {
                    engine.VoxelPlace.SetWeather(entry.Place, ow.Wind, ow.WarmthKelvin, ow.RainMmPerHour);
                    entry.AppliedWeather = ow;
                }

                if (elapsed > 0d)
                {
                    entry.Drift?.Update((float)elapsed, ow.Wind);
                }
            }

            if (!entry.Pinned && entry.SourceIds.Count == 0 && (simTimeSeconds - entry.CreatedAtSeconds) >= IndoorSmokeDefaults.MinPlaceLifetimeSeconds)
            {
                SmokeReadout readout = engine.Smoke.Read(entry.Place);
                bool hasFireInside = HasActiveFireInside(entry);
                if (!hasFireInside
                    && readout.AtRest
                    && readout.Smoke < IndoorSmokeDefaults.IdleSmokeThresholdGrams
                    && readout.Steam < IndoorSmokeDefaults.IdleSmokeThresholdGrams)
                {
                    entry.IdleSeconds += elapsed;
                    if (entry.IdleSeconds >= IndoorSmokeDefaults.IdleReclaimSeconds)
                    {
                        DisposePlaceAt(index);
                        placesChanged = true;
                    }
                }
                else
                {
                    entry.IdleSeconds = 0d;
                }
            }
        }

        if (placesChanged)
        {
            SyncFirePlaces();
            SyncFogVolumeSignal();
        }

        RecordUpdateCost(began);
    }

    public void Restart()
    {
        ClearAll();
        simTimeSeconds = 0d;
        sinceFireScan = 0d;
        sinceWeatherSync = 0d;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        frame.Rebased -= OnRebased;
        chemistry.SessionFireChanged -= OnSessionFireChanged;
        ClearAll();
    }

    /// <summary>
    /// Immediately disposes every <c>VoxelPlace</c> belonging to <paramref name="session"/>. Must be called before a
    /// separate dungeon/cave or debug-room <see cref="SpatialSession"/> is disposed.
    /// </summary>
    internal void DisposeSessionPlaces(SpatialSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        bool removed = false;
        for (int index = places.Count - 1; index >= 0; index--)
        {
            if (ReferenceEquals(places[index].Session, session))
            {
                DisposePlaceAt(index);
                removed = true;
            }
        }

        if (removed)
        {
            SyncFirePlaces();
            SyncFogVolumeSignal();
        }
    }

    /// <summary>
    /// Injects an instantaneous puff of smoke, heat, and optional steam into the bounded <c>VoxelPlace</c> covering
    /// <paramref name="localPos"/> (creating one automatically when needed). Primary hook for #12436 indoor black-powder
    /// smoke, explosions, and gameplay events.
    /// </summary>
    /// <param name="requireIndoor">
    /// When true on an overworld session, returns null without allocating a place if the spot has open sky directly
    /// above it (so callers like #12436 can route open-air shots to <c>engine.PowderSmoke</c> instead).
    /// </param>
    internal VoxelPlace? PuffSmoke(
        SpatialSession session,
        Vector3 localPos,
        Vector3 halfExtents,
        float smokeGrams,
        float joules,
        float steamGrams = 0f,
        bool isOverworld = true,
        bool isUnderground = false,
        double voxelSize = TerrainConstants.VoxelSize,
        (Vector3 Min, Vector3 Max)? bounds = null,
        bool requireIndoor = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (requireIndoor && isOverworld && !isUnderground)
        {
            Vector3 world = frame.ToWorld(localPos);
            if (!chemistry.HasSolidRoofAbove((long)Math.Floor(world.X), (long)Math.Floor(world.Y), (long)Math.Floor(world.Z)))
            {
                return null;
            }
        }

        ActiveSmokePlace? entry = EnsurePlaceInternal(session, localPos, isOverworld, isUnderground, voxelSize, bounds, pinned: false);
        if (entry is null)
        {
            return null;
        }

        entry.IdleSeconds = 0d;
        engine.Smoke.Puff(entry.Place, new SmokePuff(localPos, halfExtents, smokeGrams, joules, steamGrams));
        return entry.Place;
    }

    /// <summary>
    /// Creates or updates a sustained smoke/heat/steam source (hearth, campfire, furnace, burning oil pool) in the bounded
    /// <c>VoxelPlace</c> covering <paramref name="localPos"/>, allocating the place automatically if needed.
    /// </summary>
    internal ulong SetSmokeSource(
        SpatialSession session,
        Vector3 localPos,
        Vector3 halfExtents,
        float watts,
        float smokeGramsPerSec,
        float radiant = IndoorSmokeDefaults.DefaultSourceRadiant,
        float steamGramsPerSec = 0f,
        ulong? sourceId = null,
        bool isOverworld = true,
        bool isUnderground = false,
        double voxelSize = TerrainConstants.VoxelSize,
        (Vector3 Min, Vector3 Max)? bounds = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ActiveSmokePlace? entry = EnsurePlaceInternal(session, localPos, isOverworld, isUnderground, voxelSize, bounds, pinned: false);
        if (entry is null)
        {
            return 0UL;
        }

        ulong id = sourceId ?? nextSourceId++;
        entry.SourceIds.Add(id);
        entry.IdleSeconds = 0d;
        engine.Smoke.SetSource(entry.Place, new SmokeSource(id, localPos, halfExtents, watts, smokeGramsPerSec, radiant, steamGramsPerSec));
        return id;
    }

    /// <summary>Removes a previously registered sustained smoke source by id. Smoke already emitted remains and clears naturally.</summary>
    internal bool RemoveSmokeSource(ulong sourceId)
    {
        foreach (ActiveSmokePlace entry in places)
        {
            if (entry.SourceIds.Remove(sourceId))
            {
                engine.Smoke.RemoveSource(entry.Place, sourceId);
                return true;
            }
        }

        return false;
    }

    /// <summary>Ensures a bounded <c>VoxelPlace</c> covers <paramref name="localPos"/> on <paramref name="session"/>.</summary>
    internal VoxelPlace? EnsurePlaceAt(
        SpatialSession session,
        Vector3 localPos,
        bool isOverworld,
        bool isUnderground = false,
        double voxelSize = TerrainConstants.VoxelSize,
        (Vector3 Min, Vector3 Max)? bounds = null,
        bool pinned = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        return EnsurePlaceInternal(session, localPos, isOverworld, isUnderground, voxelSize, bounds, pinned)?.Place;
    }

    /// <summary>Samples smoke, warmth, draught, and visible steam at <paramref name="localPos"/> on <paramref name="session"/>.</summary>
    internal SmokeSample SampleAt(SpatialSession session, Vector3 localPos)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (places.Count == 0)
        {
            return default;
        }

        ActiveSmokePlace? place = FindCoveringPlace(session, localPos);
        return place is not null ? engine.Smoke.Sample(place.Place, localPos) : default;
    }

    /// <summary>Samples smoke, warmth, draught, and visible steam at the player's current eye height.</summary>
    internal SmokeSample SamplePlayerEyes()
    {
        if (places.Count == 0)
        {
            return default;
        }

        ActiveSmokeSpace space = activeSpace();
        if (space.Session is null)
        {
            return default;
        }

        Vector3 eyeLocal = ToSessionLocal(playerEyePos(), space.IsOverworld);
        return SampleAt(space.Session, eyeLocal);
    }

    /// <summary>Reads integrated smoke, steam, and light transmittance (<see cref="SmokeLine.Seen"/>) between two local points.</summary>
    internal SmokeLine ReadAlong(SpatialSession session, Vector3 fromLocal, Vector3 toLocal)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (places.Count == 0)
        {
            return new SmokeLine(0f, FullVisibility, 0f);
        }

        float totalSmoke = 0f;
        float totalSteam = 0f;
        float seen = FullVisibility;
        bool sampled = false;
        foreach (ActiveSmokePlace entry in places)
        {
            if (!ReferenceEquals(entry.Session, session))
            {
                continue;
            }

            SmokeLine line = engine.Smoke.ReadAlong(new SmokeLineRequest(entry.Place, fromLocal, toLocal));
            totalSmoke += line.Smoke;
            totalSteam += line.Steam;
            seen *= Math.Clamp(line.Seen, MinVisibility, FullVisibility);
            sampled = true;
        }

        return sampled ? new SmokeLine(totalSmoke, seen, totalSteam) : new SmokeLine(0f, FullVisibility, 0f);
    }

    /// <summary>Share of light (0..1) passing through active indoor smoke between <paramref name="fromLocal"/> and <paramref name="toLocal"/>.</summary>
    internal float VisibilityThroughSmoke(SpatialSession session, Vector3 fromLocal, Vector3 toLocal) =>
        ReadAlong(session, fromLocal, toLocal).Seen;

    /// <summary>Disposes every active <c>VoxelPlace</c>, drift emitter, and source cleanly.</summary>
    internal void ClearAll()
    {
        if (places.Count > 0)
        {
            for (int index = places.Count - 1; index >= 0; index--)
            {
                DisposePlaceAt(index);
            }
        }

        SyncFirePlaces();
        SyncFogVolumeSignal();
    }

    // --- Live debug commands (craft.smoke.*) ---

    internal string StatusReadout()
    {
        ActiveSmokeSpace space = activeSpace();
        string spaceKind = space.Session is null ? "none" : space.IsOverworld ? (space.IsUnderground ? "overworld-cave" : "overworld") : "separate-cave";
        if (places.Count == 0)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"smoke activePlaces=0 space={spaceKind} fogVolumes={fogVolumesSignalled} updateMs={updateMilliseconds:0.00} worstMs={worstUpdateMilliseconds:0.00} rebases={rebaseCount}");
        }

        double totalSmoke = 0, totalAdded = 0, totalVented = 0, totalRemoved = 0;
        double totalHeat = 0, totalSteam = 0;
        ulong maxStepUs = 0, maxDrawUs = 0;
        double totalLoad = 0;
        uint totalCells = 0, totalDrawnCells = 0;
        List<string> placeSummaries = [];

        foreach (ActiveSmokePlace entry in places)
        {
            SmokeReadout sr = engine.Smoke.Read(entry.Place);
            VoxelPlaceReadout pr = engine.VoxelPlace.Read(entry.Place);
            totalSmoke += sr.Smoke;
            totalAdded += sr.SmokeAdded;
            totalVented += sr.SmokeVented;
            totalRemoved += sr.SmokeRemoved;
            totalHeat += sr.Heat;
            totalSteam += sr.Steam;
            totalLoad += sr.Load;
            totalCells += sr.Cells;
            totalDrawnCells += sr.DrawnCells;
            if (sr.StepMicroseconds > maxStepUs) maxStepUs = sr.StepMicroseconds;
            if (sr.DrawMicroseconds > maxDrawUs) maxDrawUs = sr.DrawMicroseconds;

            bool fireLinked = chemistry.FireForSession(entry.Session) is not null;
            placeSummaries.Add(string.Create(CultureInfo.InvariantCulture,
                $"#{entry.Slot}[{(entry.IsOverworld ? (entry.IsUnderground ? "ow-cave" : "house") : "cave")} min={entry.Box.MinX},{entry.Box.MinY},{entry.Box.MinZ} size={entry.Box.SizeX}x{entry.Box.SizeY}x{entry.Box.SizeZ} cells={pr.CellsX}x{pr.CellsY}x{pr.CellsZ} reads={pr.Reads} smoke={sr.Smoke:0.00}g added={sr.SmokeAdded:0.00}g vented={sr.SmokeVented:0.00}g heat={sr.Heat / 1000.0:0.0}kJ steam={sr.Steam:0.00}g sources={entry.SourceIds.Count} fireLinked={fireLinked} atRest={sr.AtRest}]"));
        }

        SmokeSample eye = SamplePlayerEyes();
        float visibility = FullVisibility;
        if (space.Session is not null)
        {
            Vector3 eyeLocal = ToSessionLocal(playerEyePos(), space.IsOverworld);
            Vector3 ahead = Vector3.Normalize(playerForward() == Vector3.Zero ? Vector3.UnitZ : playerForward());
            visibility = VisibilityThroughSmoke(space.Session, eyeLocal, eyeLocal + (ahead * IndoorSmokeDefaults.DefaultVisibilityProbeMetres));
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"smoke activePlaces={places.Count} space={spaceKind} fogVolumes={fogVolumesSignalled} total={totalSmoke:0.00}g (added={totalAdded:0.00}g vented={totalVented:0.00}g settled={totalRemoved:0.00}g) heat={totalHeat / 1000.0:0.0}kJ steam={totalSteam:0.00}g ") +
            string.Create(CultureInfo.InvariantCulture,
            $"eye=[inside={eye.Inside} smoke={eye.Smoke:0.000}g/m3 warmth={eye.Warmth:0.0}K steam={eye.Steam:0.000}g/m3 draught={eye.Flow.Length():0.00}m/s vis5m={visibility:0.000}] ") +
            string.Create(CultureInfo.InvariantCulture,
            $"worker=[cells={totalCells} drawnCells={totalDrawnCells} stepUs={maxStepUs} drawUs={maxDrawUs} load={totalLoad:P2}] updateMs={updateMilliseconds:0.00} worstMs={worstUpdateMilliseconds:0.00} rebases={rebaseCount} | ") +
            string.Join(" ; ", placeSummaries);
    }

    internal string PlaceCommand(string xText, string yText, string zText)
    {
        ActiveSmokeSpace space = activeSpace();
        if (space.Session is null)
        {
            return "refused: no active spatial session";
        }

        Vector3 targetPos;
        if (string.IsNullOrWhiteSpace(xText))
        {
            targetPos = playerEyePos();
        }
        else if (TryParseCoordinates(xText, yText, zText, out Vector3 parsed))
        {
            targetPos = parsed;
        }
        else
        {
            return "refused: expected craft.smoke.place or craft.smoke.place <x> <y> <z>";
        }

        Vector3 localPos = ToSessionLocal(targetPos, space.IsOverworld);
        ActiveSmokePlace? entry = EnsurePlaceInternal(space.Session, localPos, space.IsOverworld, space.IsUnderground, space.VoxelSize, space.Bounds, pinned: true);
        if (entry is null)
        {
            return "refused: could not create voxel place";
        }

        VoxelPlaceReadout pr = engine.VoxelPlace.Read(entry.Place);
        return string.Create(CultureInfo.InvariantCulture,
            $"smoke place #{entry.Slot} ready min={entry.Box.MinX},{entry.Box.MinY},{entry.Box.MinZ} size={entry.Box.SizeX}x{entry.Box.SizeY}x{entry.Box.SizeZ} subdivide={entry.Box.Subdivide} cell={entry.Box.Cell} cells={pr.CellsX}x{pr.CellsY}x{pr.CellsZ} reads={pr.Reads} fogRegion={entry.FogRegionId}");
    }

    internal string SourceCommand(double x, double y, double z, float watts, float smokeGramsPerSec)
    {
        ActiveSmokeSpace space = activeSpace();
        if (space.Session is null)
        {
            return "refused: no active spatial session";
        }

        Vector3 worldOrSessionPos = new((float)x, (float)y, (float)z);
        Vector3 localPos = ToSessionLocal(worldOrSessionPos, space.IsOverworld);
        ulong id = SetSmokeSource(
            space.Session,
            localPos,
            new Vector3(IndoorSmokeDefaults.DefaultSourceHalfExtent),
            watts,
            smokeGramsPerSec,
            IndoorSmokeDefaults.DefaultSourceRadiant,
            steamGramsPerSec: 0f,
            sourceId: null,
            isOverworld: space.IsOverworld,
            isUnderground: space.IsUnderground,
            voxelSize: space.VoxelSize,
            bounds: space.Bounds);

        if (id == 0UL)
        {
            return "refused: could not place smoke source";
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"smoke source #{id} at {x:0.##},{y:0.##},{z:0.##} watts={watts:0}W smoke={smokeGramsPerSec:0.###}g/s activePlaces={places.Count}");
    }

    internal string PuffCommand(double x, double y, double z, float grams, float joules, float steam)
    {
        ActiveSmokeSpace space = activeSpace();
        if (space.Session is null)
        {
            return "refused: no active spatial session";
        }

        Vector3 worldOrSessionPos = new((float)x, (float)y, (float)z);
        Vector3 localPos = ToSessionLocal(worldOrSessionPos, space.IsOverworld);
        VoxelPlace? place = PuffSmoke(
            space.Session,
            localPos,
            new Vector3(IndoorSmokeDefaults.DefaultPuffHalfExtent),
            grams,
            joules,
            steam,
            isOverworld: space.IsOverworld,
            isUnderground: space.IsUnderground,
            voxelSize: space.VoxelSize,
            bounds: space.Bounds,
            requireIndoor: false);

        if (place is null)
        {
            return "refused: could not puff smoke";
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"smoke puff at {x:0.##},{y:0.##},{z:0.##} smoke={grams:0.##}g heat={joules:0}J steam={steam:0.##}g activePlaces={places.Count}");
    }

    internal string ClearCommand()
    {
        int removed = places.Count;
        ClearAll();
        return string.Create(CultureInfo.InvariantCulture, $"cleared {removed} smoke place(s); fogVolumes={fogVolumesSignalled}");
    }

    internal string SampleCommand(double x, double y, double z)
    {
        ActiveSmokeSpace space = activeSpace();
        if (space.Session is null)
        {
            return "refused: no active spatial session";
        }

        Vector3 localPos = ToSessionLocal(new Vector3((float)x, (float)y, (float)z), space.IsOverworld);
        SmokeSample sample = SampleAt(space.Session, localPos);
        return string.Create(CultureInfo.InvariantCulture,
            $"sample at {x:0.##},{y:0.##},{z:0.##} inside={sample.Inside} solid={sample.Solid} smoke={sample.Smoke:0.0000}g/m3 warmth={sample.Warmth:0.00}K steam={sample.Steam:0.0000}g/m3 draught={sample.Flow.Length():0.00}m/s");
    }

    internal string LineCommand(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        ActiveSmokeSpace space = activeSpace();
        if (space.Session is null)
        {
            return "refused: no active spatial session";
        }

        Vector3 fromLocal = ToSessionLocal(new Vector3((float)x1, (float)y1, (float)z1), space.IsOverworld);
        Vector3 toLocal = ToSessionLocal(new Vector3((float)x2, (float)y2, (float)z2), space.IsOverworld);
        SmokeLine line = ReadAlong(space.Session, fromLocal, toLocal);
        return string.Create(CultureInfo.InvariantCulture,
            $"line ({x1:0.##},{y1:0.##},{z1:0.##})->({x2:0.##},{y2:0.##},{z2:0.##}) smoke={line.Smoke:0.0000}g/m2 steam={line.Steam:0.0000}g/m2 seen={line.Seen:0.0000}");
    }

    // --- Internal implementation ---

    private void ScanOverworldStructuralFires(ActiveSmokeSpace space)
    {
        Fire? fire = chemistry.ActiveEngineFire;
        if (fire is null)
        {
            return;
        }

        FireReadout readout = engine.Fire.Read(fire);
        if (readout.AtRest || readout.Burning == 0)
        {
            return;
        }

        ReadOnlySpan<FireSpot> spots = engine.Fire.ReadBurning(fire).Span;
        if (spots.IsEmpty)
        {
            return;
        }

        int stride = Math.Max(1, spots.Length / MaxFireSpotsPerScan);
        for (int index = 0; index < spots.Length; index += stride)
        {
            Vector3 localPos = spots[index].Position;
            Vector3 worldPos = frame.ToWorld(localPos);
            long cellX = (long)Math.Floor(worldPos.X);
            long cellY = (long)Math.Floor(worldPos.Y);
            long cellZ = (long)Math.Floor(worldPos.Z);

            if (FindCoveringPlaceByVoxel(space.Session!, cellX, cellY, cellZ) is not null)
            {
                continue;
            }

            if (!IsNearStructuralBurnBlock(cellX, cellY, cellZ))
            {
                continue;
            }

            _ = EnsurePlaceInternal(space.Session!, localPos, isOverworld: true, isUnderground: space.IsUnderground,
                voxelSize: space.VoxelSize, bounds: null, pinned: false);
            if (places.Count >= IndoorSmokeDefaults.MaxActivePlaces)
            {
                break;
            }
        }
    }

    private bool IsNearStructuralBurnBlock(long x, long y, long z)
    {
        foreach ((long dx, long dy, long dz) in FaceNeighbours)
        {
            BlockId block = (BlockId)terrain.MaterialAt(new VoxelAddress(x + dx, y + dy, z + dz));
            if (IndoorSmokeMaterials.IsStructuralBurnBlock(block))
            {
                return true;
            }
        }

        return false;
    }

    private void ScanSeparateSpaceFires(ActiveSmokeSpace space)
    {
        Fire? fire = chemistry.FireForSession(space.Session!);
        if (fire is null)
        {
            return;
        }

        FireReadout readout = engine.Fire.Read(fire);
        if (readout.AtRest || readout.Burning == 0)
        {
            return;
        }

        ReadOnlySpan<FireSpot> spots = engine.Fire.ReadBurning(fire).Span;
        if (spots.IsEmpty)
        {
            return;
        }

        int stride = Math.Max(1, spots.Length / MaxFireSpotsPerScan);
        for (int index = 0; index < spots.Length; index += stride)
        {
            Vector3 sessionPos = spots[index].Position;
            if (FindCoveringPlace(space.Session!, sessionPos) is not null)
            {
                continue;
            }

            _ = EnsurePlaceInternal(space.Session!, sessionPos, isOverworld: false, isUnderground: true,
                voxelSize: space.VoxelSize, bounds: space.Bounds, pinned: false);
            if (places.Count >= IndoorSmokeDefaults.MaxActivePlaces)
            {
                break;
            }
        }
    }

    private bool HasActiveFireInside(ActiveSmokePlace entry)
    {
        Fire? fire = chemistry.FireForSession(entry.Session);
        if (fire is null)
        {
            return false;
        }

        FireReadout readout = engine.Fire.Read(fire);
        if (readout.AtRest || readout.Burning == 0)
        {
            return false;
        }

        ReadOnlySpan<FireSpot> spots = engine.Fire.ReadBurning(fire).Span;
        int stride = Math.Max(1, spots.Length / MaxFireSpotsPerScan);
        for (int index = 0; index < spots.Length; index += stride)
        {
            if (entry.IsOverworld)
            {
                Vector3 worldPos = frame.ToWorld(spots[index].Position);
                long x = (long)Math.Floor(worldPos.X);
                long y = (long)Math.Floor(worldPos.Y);
                long z = (long)Math.Floor(worldPos.Z);
                if (entry.Box.ContainsVoxel(x, y, z))
                {
                    return true;
                }
            }
            else if (entry.Box.ContainsSessionPoint(spots[index].Position, entry.VoxelSize))
            {
                return true;
            }
        }

        return false;
    }

    private ActiveSmokePlace? EnsurePlaceInternal(
        SpatialSession session,
        Vector3 localPos,
        bool isOverworld,
        bool isUnderground,
        double voxelSize,
        (Vector3 Min, Vector3 Max)? bounds,
        bool pinned)
    {
        ActiveSmokePlace? existing = FindCoveringPlace(session, localPos);
        if (existing is not null)
        {
            if (pinned)
            {
                existing.Pinned = true;
            }

            existing.IdleSeconds = 0d;
            return existing;
        }

        if (places.Count >= IndoorSmokeDefaults.MaxActivePlaces)
        {
            EvictOnePlace(localPos, isOverworld);
        }

        int slot = AllocateSlot();
        if (slot < 0)
        {
            return null;
        }

        IndoorSmokeBox box;
        if (isOverworld)
        {
            Vector3 worldPos = frame.ToWorld(localPos);
            long anchorX = (long)Math.Floor(worldPos.X);
            long anchorY = (long)Math.Floor(worldPos.Y);
            long anchorZ = (long)Math.Floor(worldPos.Z);
            box = isUnderground
                ? IndoorSmokeBox.ForCavePoint(worldPos, TerrainConstants.VoxelSize, bounds)
                : IndoorSmokeBox.ForOverworldPoint(anchorX, anchorY, anchorZ, terrain.MaterialAt);
        }
        else
        {
            box = IndoorSmokeBox.ForCavePoint(localPos, voxelSize, bounds);
        }

        uint fogRegionId = ProductIds.IndoorSmokeFogRegionBase + (uint)slot;
        ulong presentationId = ProductIds.IndoorSmokePresentationBase + (ulong)slot;

        VoxelPlace place = engine.VoxelPlace.Create(new VoxelPlaceCreateRequest(
            session,
            box.MinVoxel,
            box.SizeX,
            box.SizeY,
            box.SizeZ,
            box.Cell,
            box.Subdivide,
            IndoorSmokeMaterials.OpenSlots));

        engine.Smoke.SetMaterials(new SmokeMaterialsRequest(place, IndoorSmokeMaterials.All));
        engine.Smoke.SetPolicy(new SmokePolicyRequest(place, IndoorSmokeDefaults.SmokeHalfLifeSeconds));

        SmokeLook look = isUnderground ? IndoorSmokeLooks.Underground : IndoorSmokeLooks.Overworld;
        engine.Smoke.Show(place, fogRegionId, look);

        IndoorSmokeWeather? appliedWeather = null;
        SmokePresentation? drift = null;
        if (isOverworld && !isUnderground)
        {
            IndoorSmokeWeather ow = ReadOverworldWeather();
            engine.VoxelPlace.SetWeather(place, ow.Wind, ow.WarmthKelvin, ow.RainMmPerHour);
            appliedWeather = ow;
            drift = new SmokePresentation(engine, place, IndoorSmokeLooks.Drift(presentationId), seed: slot + 1);
        }

        ActiveSmokePlace created = new()
        {
            Slot = slot,
            FogRegionId = fogRegionId,
            PresentationId = presentationId,
            Session = session,
            IsOverworld = isOverworld,
            IsUnderground = isUnderground,
            VoxelSize = voxelSize,
            Box = box,
            Place = place,
            Drift = drift,
            Pinned = pinned,
            CreatedAtSeconds = simTimeSeconds,
            AppliedWeather = appliedWeather,
        };

        places.Add(created);
        SyncFirePlaces();
        SyncFogVolumeSignal();
        return created;
    }

    private ActiveSmokePlace? FindCoveringPlace(SpatialSession session, Vector3 localPos)
    {
        foreach (ActiveSmokePlace entry in places)
        {
            if (!ReferenceEquals(entry.Session, session))
            {
                continue;
            }

            Vector3 absolutePos = entry.IsOverworld ? frame.ToWorld(localPos) : localPos;
            if (entry.Box.ContainsSessionPoint(absolutePos, entry.VoxelSize))
            {
                return entry;
            }
        }

        return null;
    }

    private ActiveSmokePlace? FindCoveringPlaceByVoxel(SpatialSession session, long voxelX, long voxelY, long voxelZ)
    {
        foreach (ActiveSmokePlace entry in places)
        {
            if (ReferenceEquals(entry.Session, session) && entry.Box.ContainsVoxel(voxelX, voxelY, voxelZ))
            {
                return entry;
            }
        }

        return null;
    }

    private void EvictOnePlace(Vector3 nearLocalPos, bool nearIsOverworld)
    {
        if (places.Count == 0)
        {
            return;
        }

        int victim = 0;
        double bestScore = double.NegativeInfinity;
        Vector3 refWorld = nearIsOverworld ? frame.ToWorld(nearLocalPos) : nearLocalPos;

        for (int index = 0; index < places.Count; index++)
        {
            ActiveSmokePlace entry = places[index];
            double distance = Vector3.Distance(entry.Box.CenterVoxel * (float)entry.VoxelSize, refWorld);
            double pinPenalty = entry.Pinned ? -10_000d : 0d;
            double sourcePenalty = entry.SourceIds.Count > 0 ? -2_000d : 0d;
            double score = distance + (entry.IdleSeconds * 10d) + pinPenalty + sourcePenalty;
            if (score > bestScore)
            {
                bestScore = score;
                victim = index;
            }
        }

        DisposePlaceAt(victim);
        SyncFirePlaces();
        SyncFogVolumeSignal();
    }

    private void PruneStaleSessionPlaces(SpatialSession? currentSession)
    {
        bool removed = false;
        for (int index = places.Count - 1; index >= 0; index--)
        {
            if (currentSession is null || !ReferenceEquals(places[index].Session, currentSession))
            {
                DisposePlaceAt(index);
                removed = true;
            }
        }

        if (removed)
        {
            SyncFirePlaces();
            SyncFogVolumeSignal();
        }
    }

    private void DisposePlaceAt(int index)
    {
        ActiveSmokePlace entry = places[index];
        places.RemoveAt(index);
        usedSlots[entry.Slot] = false;

        entry.Drift?.Dispose();
        entry.Drift = null;

        // Detach from the session's engine.Fire before disposing its VoxelPlace so the fire solver never references a dead handle.
        if (chemistry.FireForSession(entry.Session) is Fire sessionFire)
        {
            VoxelPlace[] remaining = [.. places.Where(p => ReferenceEquals(p.Session, entry.Session)).Select(p => p.Place)];
            engine.Fire.SetPlaces(sessionFire, remaining);
        }

        engine.Smoke.Hide(entry.Place);
        entry.Place.Dispose();
    }

    private void SyncFirePlaces()
    {
        foreach ((SpatialSession session, Fire fire) in chemistry.ActiveFires)
        {
            VoxelPlace[] sessionPlaces = [.. places.Where(p => ReferenceEquals(p.Session, session)).Select(p => p.Place)];
            engine.Fire.SetPlaces(fire, sessionPlaces);
        }
    }

    private void OnSessionFireChanged(SpatialSession session, Fire? fire)
    {
        if (disposed || fire is null)
        {
            return;
        }

        VoxelPlace[] sessionPlaces = [.. places.Where(p => ReferenceEquals(p.Session, session)).Select(p => p.Place)];
        if (sessionPlaces.Length > 0)
        {
            engine.Fire.SetPlaces(fire, sessionPlaces);
        }
    }

    private void OnRebased(Vector3 _)
    {
        rebaseCount++;
        if (disposed)
        {
            return;
        }

        // VoxelPlace stores world voxel addresses and shifts its fog region automatically on WorldOrigin commit.
        // Recreate SmokePresentation on overworld places so exterior particle place lists snap immediately to the new local origin.
        foreach (ActiveSmokePlace entry in places)
        {
            if (!entry.IsOverworld || entry.Drift is null)
            {
                continue;
            }

            entry.Drift.Dispose();
            entry.Drift = new SmokePresentation(engine, entry.Place, IndoorSmokeLooks.Drift(entry.PresentationId), seed: entry.Slot + 1);
        }
    }

    private void SyncFogVolumeSignal()
    {
        bool wanted = places.Count > 0;
        if (wanted == fogVolumesSignalled)
        {
            return;
        }

        fogVolumesSignalled = wanted;
        smokeFogVolumes(wanted);
    }

    private IndoorSmokeWeather ReadOverworldWeather()
    {
        if (chemistry.CurrentFireWeather is WorldFireWeather fireWeather)
        {
            return IndoorSmokeWeather.From(fireWeather, weather.LocalChannels.Cold);
        }

        Vector3 eye = playerEyePos();
        EnvironmentChannels channels = weather.LocalChannels;
        WorldFireWeather computed = WorldFireWeather.From(channels.Wind, channels.Precipitation, weather.Field.Flow(eye.X, eye.Z), snowCover: 0d);
        return IndoorSmokeWeather.From(computed, channels.Cold);
    }

    private Vector3 ToSessionLocal(Vector3 worldOrSessionPos, bool isOverworld) =>
        isOverworld ? frame.ToLocal(worldOrSessionPos) : worldOrSessionPos;

    private int AllocateSlot()
    {
        for (int index = 0; index < usedSlots.Length; index++)
        {
            if (!usedSlots[index])
            {
                usedSlots[index] = true;
                return index;
            }
        }

        return -1;
    }

    private void RecordUpdateCost(long began)
    {
        double ms = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        updateMilliseconds = (updateMilliseconds * StepCostKept) + (ms * (1d - StepCostKept));
        worstUpdateMilliseconds = Math.Max(worstUpdateMilliseconds * WorstUpdateKept, ms);
    }

    private static bool TryParseCoordinates(string xText, string yText, string zText, out Vector3 position)
    {
        if (double.TryParse(xText, NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
            && double.TryParse(yText, NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
            && double.TryParse(zText, NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
        {
            position = new Vector3((float)x, (float)y, (float)z);
            return true;
        }

        position = default;
        return false;
    }
}
