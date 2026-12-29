using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Water;

/// <summary>
/// One sampled point of the Engine's sea in world space (#12715): whether <c>engine.Ocean</c> is active and owns a share
/// of the water here, the wave surface and bed heights in world metres, whether water stands here, whether the query point
/// is under the wave surface, and the water's orbital velocity and surface normal.
/// </summary>
internal readonly record struct WorldOceanSample(
    bool Active,
    float Share,
    double SurfaceWorldY,
    double BedWorldY,
    double Depth,
    bool Wet,
    bool Submerged,
    Vector3 Velocity,
    Vector3 Normal)
{
    internal static WorldOceanSample Inactive => default;
}

/// <summary>
/// Owns Wandering's Engine sea (<c>engine.Ocean</c>, #12715): anchors one ocean to the walking <see cref="SpatialSession"/>
/// at sea level so <see cref="WorldOrigin"/> rebases never shift waves or coastlines, streams snapped <see cref="OceanCoast"/>
/// windows asynchronously as the player crosses continents, drives <see cref="OceanConditions"/> from <see cref="SeaState"/>,
/// samples waves for swimming and <see cref="BoatFloat"/> buoyancy, honors <see cref="RendererSettingsReadout.OceanRefusal"/>
/// and the player's "Waves on the sea" toggle, and hides the sea when viewing the world map, a separate space, or deep caves.
/// </summary>
internal sealed class WorldOcean : IDisposable
{
    /// <summary>Transition duration (seconds) when weather changes ocean wind/swell smoothly.</summary>
    private const float WeatherTransitionSeconds = 6f;

    /// <summary>Minimum interval (seconds) between weather-driven <c>SetConditions</c> calls so the Engine's 4-slot queue never saturates.</summary>
    private const double ConditionIntervalSeconds = 2d;

    /// <summary>Thresholds for pushing updated weather wind conditions to the Engine's sea.</summary>
    private const double WindSpeedDeltaThreshold = 0.35d;
    private const float WindDirectionDotThreshold = 0.996f;

    /// <summary>Minimum sea share (0..1) at which the Engine's native underwater pass owns underwater visuals instead of the legacy murk veil.</summary>
    internal const float NativeUnderwaterMinShare = 0.5f;

    private const double BytesPerMegabyte = 1024d * 1024d;

    private readonly IEngineContext engine;
    private readonly TerrainRecipe recipe;
    private readonly WorldFrame frame;
    private readonly Action onCoverageChanged;
    private readonly Vector3[] samplePoint = new Vector3[1];
    private readonly OceanSample[] sampleBuffer = new OceanSample[1];

    private SpatialSession? session;
    private Ocean? ocean;
    private OceanLook look;
    private OceanCoast? coast;
    private Task<OceanCoast>? pendingCoast;
    private volatile bool active;

    private bool started;
    private bool wavesEnabled = true;
    private bool sceneVisible = true;
    private bool shown;
    private bool disposed;
    private RendererSettingRefusal refusal = RendererSettingRefusal.None;

    private double farReachMetres;
    private double lastConditionSeconds = double.NegativeInfinity;
    private double lastSentWindSpeed = double.NaN;
    private Vector2 lastSentWindDir = Vector2.UnitX;
    private double? lastHeldWind;
    private double played;
    private double lastEngineTime = double.NaN;

    internal WorldOcean(IEngineContext engine, TerrainRecipe recipe, WorldFrame frame, Action onCoverageChanged)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.recipe = recipe ?? throw new ArgumentNullException(nameof(recipe));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.onCoverageChanged = onCoverageChanged ?? throw new ArgumentNullException(nameof(onCoverageChanged));
        Sea = new SeaState();
    }

    /// <summary>Weather-driven wind and swell state shared with lake windbinding and readouts.</summary>
    internal SeaState Sea { get; }

    /// <summary>
    /// True when the Engine's sea is live for the current coast: option enabled, GPU supports compute shaders, ocean created,
    /// and the current coast window actually reaches the sea. Lock-free so <c>FarField</c> workers can read it safely.
    /// </summary>
    internal bool IsActive => active;

    /// <summary>True when the Engine's sea is currently shown in the scene (active and not hidden by map/cave/separate space).</summary>
    internal bool IsShown => shown;

    /// <summary>Last observed <see cref="RendererSettingsReadout.OceanRefusal"/> from the Engine renderer.</summary>
    internal RendererSettingRefusal Refusal => refusal;

    /// <summary>Latest committed coast grid, or null before startup.</summary>
    internal OceanCoast? Coast => Volatile.Read(ref coast);

    /// <summary>Player/video option ("Waves on the sea"): when false, falls back to calm <c>MaterialWater</c> sea surfaces.</summary>
    internal bool WavesEnabled
    {
        get => wavesEnabled;
        set
        {
            if (wavesEnabled == value) return;
            wavesEnabled = value;
            if (started) ReconcileLifecycle();
        }
    }

    /// <summary>
    /// Updates whether the overworld scene can show the sea (false on the world map, in a separate space/dungeon, or deep in a cave).
    /// Hiding keeps the coast and sea waves ready so returning to the open world costs zero rebuilds.
    /// </summary>
    internal void SetSceneVisible(bool visible)
    {
        if (sceneVisible == visible) return;
        sceneVisible = visible;
        SyncVisibility();
    }

    /// <summary>Updates the far-field reach (metres) so streaming continent coast windows stay wider than visible terrain.</summary>
    internal void SetFarReach(double reachMetres)
    {
        farReachMetres = Math.Max(0d, reachMetres);
    }

    /// <summary>
    /// Starts the sea bound to the walking <see cref="SpatialSession"/>. On regional worlds (&lt;= 8 km) the whole-world coast
    /// grid is built immediately; on larger continents the initial window builds synchronously at the player's actual arrival
    /// position on the first <see cref="FollowPosition"/> / <see cref="Advance"/> call so coastal ports start on frame 1 with
    /// zero flat-water pop.
    /// </summary>
    internal void Start(SpatialSession walkingSession, double initialFarReachMetres)
    {
        ArgumentNullException.ThrowIfNull(walkingSession);
        if (disposed) throw new ObjectDisposedException(nameof(WorldOcean));
        session = walkingSession;
        farReachMetres = Math.Max(0d, initialFarReachMetres);
        look = engine.Ocean.PresetLook(OceanWater.Temperate);
        refusal = engine.RendererSettings.Read().OceanRefusal;
        started = true;

        if (recipe.Configuration.Size <= OceanCoast.WholeWorldLimitMetres)
        {
            BuildInitialCoast(Vector3.Zero, notify: false);
        }
        else
        {
            ReconcileLifecycle(notify: false);
        }
    }

    /// <summary>Ensures a streaming continent has its initial coast window built around the player's arrival position.</summary>
    internal void FollowPosition(Vector3 playerWorld)
    {
        if (!started || disposed) return;
        if (Volatile.Read(ref coast) is null)
        {
            BuildInitialCoast(playerWorld, notify: true);
        }
    }

    private void BuildInitialCoast(Vector3 aroundWorld, bool notify)
    {
        CoastWindow window = OceanCoast.PlanWindow(recipe.Configuration.Size, aroundWorld.X, aroundWorld.Z, farReachMetres);
        OceanCoast initial = OceanCoast.Build(recipe, window);
        Volatile.Write(ref coast, initial);
        if (initial.Approximate && recipe.Regions is MapRegions regions)
        {
            regions.Prefetch(window.CornerX, window.CornerZ, window.MaxX, window.MaxZ);
        }

        ReconcileLifecycle(notify: notify);
    }

    /// <summary>
    /// Advances sea wind/swell from live weather, pushes debounced <c>SetConditions</c>, polls or schedules asynchronous
    /// continent coast recentering, and reconciles renderer refusals.
    /// </summary>
    internal void Advance(double seconds, double gameHours, double windChannel, Vector2 flow, Vector3 playerWorld)
    {
        if (disposed) return;
        Sea.Advance(seconds, gameHours, windChannel, flow);
        played += Math.Max(0d, seconds);
        if (!started) return;

        RendererSettingRefusal latestRefusal = engine.RendererSettings.Read().OceanRefusal;
        if (latestRefusal != refusal)
        {
            refusal = latestRefusal;
            ReconcileLifecycle();
        }

        if (Volatile.Read(ref coast) is null)
        {
            BuildInitialCoast(playerWorld, notify: true);
        }

        PollPendingCoast();
        MaybeScheduleCoast(playerWorld);

        if (ocean is not null)
        {
            PushConditionsIfNeeded();
        }
    }

    /// <summary>
    /// Lock-free sea share (0..1) at any world coordinate for <c>WaterSurfaces</c> and <c>FarField</c> workers.
    /// Returns 0 when <c>engine.Ocean</c> is inactive (inland, option off, or renderer refusal) so flat water draws the sea.
    /// </summary>
    internal float ShareAt(double x, double z) =>
        active && Volatile.Read(ref coast) is OceanCoast current ? current.ShareAt(x, z) : 0f;

    /// <summary>Samples the Engine's ocean at a world coordinate for swimming, floating, and diagnostics.</summary>
    internal WorldOceanSample SampleAt(double worldX, double worldY, double worldZ)
    {
        if (!active || ocean is null) return WorldOceanSample.Inactive;
        OceanSample sample = SampleAtLocal(frame.ToLocal(worldX, worldY, worldZ));
        if (sample.Share <= 0f) return WorldOceanSample.Inactive;
        double originY = frame.Origin.Y;
        return new WorldOceanSample(
            Active: true,
            Share: sample.Share,
            SurfaceWorldY: sample.Surface + originY,
            BedWorldY: sample.Bed + originY,
            Depth: sample.Depth,
            Wet: sample.Wet,
            Submerged: sample.Submerged,
            Velocity: sample.Velocity,
            Normal: sample.Normal);
    }

    /// <summary>
    /// Whether the player's eye (in scene-local space) is submerged inside the shown Engine ocean's waves,
    /// where the Engine's native underwater shader owns the view instead of the legacy murk veil.
    /// </summary>
    internal bool IsEyeUnderwater(Vector3 localEye)
    {
        if (!shown || ocean is null) return false;
        OceanSample sample = SampleAtLocal(localEye);
        return sample.Submerged && sample.Share >= NativeUnderwaterMinShare;
    }

    /// <summary>
    /// Blocks until any in-flight coast build finishes and commits it; used only by focused tests to avoid timing races.
    /// </summary>
    internal void WaitForPendingCoast()
    {
        if (pendingCoast is Task<OceanCoast> task)
        {
            task.GetAwaiter().GetResult();
            PollPendingCoast();
        }
    }

    /// <summary>Forces an immediate coast rebuild around <paramref name="worldPoint"/> (for tests after teleports).</summary>
    internal void RebuildCoastAt(double worldX, double worldZ)
    {
        if (!started || disposed) return;
        pendingCoast = null;
        CoastWindow window = OceanCoast.PlanWindow(recipe.Configuration.Size, worldX, worldZ, farReachMetres);
        CommitCoast(OceanCoast.Build(recipe, window));
    }

    internal string Readout()
    {
        OceanCoast? current = Volatile.Read(ref coast);
        string coastText = current is null ? "none" : current.Readout();
        if (ocean is null)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"ocean active={active} shown={shown} waves={wavesEnabled} refusal={refusal} sea=[{Sea.Readout()}] coast=[{coastText}]");
        }

        OceanReadout r = engine.Ocean.Read(ocean);
        return string.Create(CultureInfo.InvariantCulture,
            $"ocean active={active} shown={shown} waves={wavesEnabled} refusal={refusal} sigH={r.SignificantHeight:F2}m level={r.Level:F2} rev={r.Revision} change={r.Change:F2} kf={r.Keyframes} kfUs={r.KeyframeMicroseconds} waitKf={r.WaitedKeyframes} waitUs={r.WaitedMicroseconds} memMB={r.ResidentBytes / BytesPerMegabyte:F1} sea=[{Sea.Readout()}] coast=[{coastText}]");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pendingCoast = null;
        DestroyOcean();
        active = false;
        Volatile.Write(ref coast, null);
    }

    private OceanSample SampleAtLocal(Vector3 localPoint)
    {
        Ocean current = ocean!;
        double engineTime = engine.Ocean.Read(current).Time;
        if (engineTime != lastEngineTime)
        {
            lastEngineTime = engineTime;
            played = engineTime;
        }

        float ahead = (float)Math.Max(0d, played - engineTime);
        samplePoint[0] = localPoint;
        ReadOnlyMemory<OceanSample> samples = engine.Ocean.Sample(new OceanSampleRequest(current, samplePoint, ahead), sampleBuffer);
        return samples.Span[0];
    }

    private void ReconcileLifecycle(bool notify = true)
    {
        bool wasActive = active;
        bool wantOcean = started && !disposed && wavesEnabled && refusal == RendererSettingRefusal.None;
        if (!wantOcean)
        {
            DestroyOcean();
            active = false;
            if (notify && wasActive) onCoverageChanged();
            return;
        }

        if (ocean is null) CreateOcean();
        OceanCoast? current = Volatile.Read(ref coast);
        bool nowActive = ocean is not null && current is { HasSea: true };
        active = nowActive;
        if (ocean is not null && current is not null) ApplyCoastToEngine(current);
        SyncVisibility();
        if (notify && nowActive != wasActive) onCoverageChanged();
    }

    private void CreateOcean()
    {
        OceanConditions conditions = Sea.ToOceanConditions();
        WorldOriginGlobalPosition anchor = new(0, (long)WaterRules.SeaSurface, 0, 0, 0, 0);
        ocean = engine.Ocean.Create(new OceanCreateRequest(
            recipe.Configuration.Seed,
            OceanCoast.OpenSeaDepth,
            conditions,
            StartSeconds: Sea.Seconds,
            Session: session is SpatialSession walking ? (OptionalSpatialSession)walking : default,
            Anchor: anchor,
            Origin: new Vector3(0f, (float)WaterRules.SeaSurface, 0f)));
        lastSentWindSpeed = Sea.WindSpeed;
        lastSentWindDir = Sea.Wind;
        lastHeldWind = Sea.HeldWind;
        lastConditionSeconds = Sea.Seconds;
        OceanReadout initial = engine.Ocean.Read(ocean);
        lastEngineTime = initial.Time;
        played = initial.Time;
        shown = false;
    }

    private void DestroyOcean()
    {
        if (ocean is null) return;
        if (shown)
        {
            engine.Ocean.Hide(ocean);
            shown = false;
        }

        ocean.Dispose();
        ocean = null;
        lastEngineTime = double.NaN;
    }

    private void ApplyCoastToEngine(OceanCoast current)
    {
        if (ocean is null) return;
        if (!current.HasSea)
        {
            // Clear any previous coast when travelling inland.
            engine.Ocean.SetCoast(new OceanCoastRequest(ocean, Vector2.Zero, OceanCoast.Spacing, 0, 0, ReadOnlyMemory<float>.Empty));
            return;
        }

        engine.Ocean.SetCoast(new OceanCoastRequest(
            ocean,
            current.Corner,
            current.Window.Spacing,
            current.Width,
            current.Length,
            current.Bed,
            ReadOnlyMemory<float>.Empty,
            current.Share));
    }

    private void SyncVisibility()
    {
        if (ocean is null)
        {
            shown = false;
            return;
        }

        bool wantShown = active && sceneVisible;
        if (wantShown && !shown)
        {
            engine.Ocean.Show(ocean, look);
            shown = true;
        }
        else if (!wantShown && shown)
        {
            engine.Ocean.Hide(ocean);
            shown = false;
        }
    }

    private void PushConditionsIfNeeded()
    {
        if (ocean is null) return;
        bool heldChanged = Sea.HeldWind != lastHeldWind;
        bool speedChanged = double.IsNaN(lastSentWindSpeed) || Math.Abs(Sea.WindSpeed - lastSentWindSpeed) >= WindSpeedDeltaThreshold;
        bool dirChanged = Vector2.Dot(Sea.Wind, lastSentWindDir) < WindDirectionDotThreshold;
        if (!heldChanged && ((!speedChanged && !dirChanged) || Sea.Seconds - lastConditionSeconds < ConditionIntervalSeconds))
        {
            return;
        }

        float transition = heldChanged ? 0f : WeatherTransitionSeconds;
        engine.Ocean.SetConditions(ocean, Sea.ToOceanConditions(), transition);
        lastSentWindSpeed = Sea.WindSpeed;
        lastSentWindDir = Sea.Wind;
        lastHeldWind = Sea.HeldWind;
        lastConditionSeconds = Sea.Seconds;
    }

    private void PollPendingCoast()
    {
        if (pendingCoast is not Task<OceanCoast> task || !task.IsCompleted) return;
        pendingCoast = null;
        if (task.IsFaulted || task.IsCanceled) return;
        CommitCoast(task.GetAwaiter().GetResult());
    }

    private void CommitCoast(OceanCoast next)
    {
        OceanCoast? previous = Volatile.Read(ref coast);
        bool wasActive = active;
        bool wasApproximate = previous?.Approximate == true;
        Volatile.Write(ref coast, next);
        bool nowActive = ocean is not null && wavesEnabled && refusal == RendererSettingRefusal.None && next.HasSea;
        active = nowActive;
        if (ocean is not null) ApplyCoastToEngine(next);
        SyncVisibility();
        // Because streaming windows snap to 256 m (exact multiple of 8 m), recentering while already coastal and exact
        // keeps identical ShareAt values on every tile inside the overlap; invalidate when active flips, rough
        // continent fallback is replaced by refined region tiles, or a teleport jumped further than one recenter step.
        bool jumped = previous is not null
            && Math.Max(Math.Abs(next.Window.CenterX - previous.Window.CenterX),
                Math.Abs(next.Window.CenterZ - previous.Window.CenterZ)) > OceanCoast.RecenterStepMetres;
        if (nowActive != wasActive || (nowActive && (jumped || (wasApproximate && !next.Approximate))))
        {
            onCoverageChanged();
        }
    }

    private void MaybeScheduleCoast(Vector3 playerWorld)
    {
        if (pendingCoast is not null) return;
        OceanCoast? current = Volatile.Read(ref coast);
        if (current is null) return;

        bool needsRecenter = current.Window.NeedsRecenter(playerWorld.X, playerWorld.Z);
        bool needsWider = !current.Window.WholeWorld
            && (current.Window.MaxX - current.Window.CenterX) < farReachMetres + OceanCoast.RecenterStepMetres;
        bool regionTilesReady = current.Approximate
            && recipe.Regions is MapRegions regions
            && regions.Ready(current.Window.CornerX, current.Window.CornerZ, current.Window.MaxX, current.Window.MaxZ);

        if (!needsRecenter && !needsWider && !regionTilesReady) return;

        CoastWindow nextWindow = needsRecenter || needsWider
            ? OceanCoast.PlanWindow(recipe.Configuration.Size, playerWorld.X, playerWorld.Z, farReachMetres)
            : current.Window;
        if (recipe.Regions is MapRegions prefetchRegions)
        {
            prefetchRegions.Prefetch(nextWindow.CornerX, nextWindow.CornerZ, nextWindow.MaxX, nextWindow.MaxZ);
        }

        TerrainRecipe capturedRecipe = recipe;
        pendingCoast = Task.Run(() => MapRegions.Carrying(offUpdate: true, () => OceanCoast.Build(capturedRecipe, nextWindow)));
    }
}
