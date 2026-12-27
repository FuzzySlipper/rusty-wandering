using System.Numerics;
using System.Reflection;
using CraftSurvive.Game.Modules.Horizon;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Focused checks for volumetric clouds, glass storm <see cref="CloudKind.Cumulonimbus"/> regions,
/// and <see cref="HorizonWeather"/> backdrop gating (#12379).
/// </summary>
internal static class VolumetricCloudsChecks
{
    private const ulong Seed = 0x12379UL;
    private const int WorldSize = 32_768;

    internal static void Run()
    {
        CheckStableRegionIds();
        string root = Path.Combine(Path.GetTempPath(), "craft-volumetric-clouds-" + Guid.NewGuid().ToString("N"));
        try
        {
            using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions
            {
                PersistenceRoot = root,
                Content = Expedition.LoadContent(),
            });
            host.Call(real =>
            {
                CheckDayNightSkyCloudRequestsAndRegionLifecycle(real);
                CheckHorizonWeatherGating(real);
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void CheckStableRegionIds()
    {
        FrontKey keyA = new(4, 12, -7, 3);
        FrontKey keyB = new(4, 13, -7, 3);
        uint idA1 = HorizonWeather.StableRegionId(keyA);
        uint idA2 = HorizonWeather.StableRegionId(keyA);
        uint idB = HorizonWeather.StableRegionId(keyB);
        Check.Equal(idA1, idA2, "glass storm region id is deterministic for the same FrontKey");
        Check.That(idA1 > 0 && idB > 0, "glass storm region ids are positive");
        Check.That(idA1 != idB, "distinct glass storm FrontKeys derive distinct ids");
    }

    private static void CheckDayNightSkyCloudRequestsAndRegionLifecycle(IEngineContext real)
    {
        List<CloudsRequest> cloudCalls = [];
        List<CloudRegionRequest> setRegions = [];
        List<uint> removedRegions = [];
        IEngineContext proxy = CloudSpyEngineProxy.Create(real, cloudCalls, setRegions, removedRegions, () => VolumetricCloudsQuality.High);

        using SpatialSession walking = proxy.Spatial.CreateSession(new SpatialSessionConfig(
            TerrainConstants.VoxelSize,
            TerrainConstants.VoxelChunkSize,
            VoxelSurfaceMode.DualContouring));
        using DayNightSky sky = new(proxy, () => Vector3.Zero, () => walking);

        // 1. Weather-map path: non-zero coverage floor (#12858), volumetric shape tuning, wisps, and walking Session.
        cloudCalls.Clear();
        sky.SetWeatherMapActive(true);
        sky.Weather(WeatherLook.Clear(Vector2.UnitX));
        Check.That(cloudCalls.Count > 0, "weather-map cloud path sends SetClouds");
        CloudsRequest mapReq = cloudCalls[^1];
        Check.That(mapReq.Coverage > 0f, $"weather-map path keeps non-zero frame-0 coverage floor ({mapReq.Coverage:F2})");
        Check.That(mapReq.Thickness > 0f, $"weather-map path passes positive cloud thickness ({mapReq.Thickness:F0}m)");
        Check.That(mapReq.EdgeSharpness > 0f && mapReq.DetailErosion > 0f, "weather-map path passes tuned EdgeSharpness and DetailErosion");
        Check.That(mapReq.Wisps > 0f, $"weather-map path passes high ice Wisps ({mapReq.Wisps:F2})");
        Check.Equal((OptionalSpatialSession)walking, mapReq.Session, "weather-map path anchors clouds to the walking SpatialSession");

        // 2. Fallback path (weather map inactive) & held twilight capture: passes Thickness, Wisps, tuning, and Session.
        cloudCalls.Clear();
        sky.SetWeatherMapActive(false);
        sky.Weather(WeatherLook.Clear(Vector2.UnitX) with { Cloud = 0.5f });
        CloudsRequest fallbackReq = cloudCalls[^1];
        Check.That(fallbackReq.Coverage > 0.45f && fallbackReq.Coverage < 0.7f,
            $"fallback coverage scales linearly for volumetric clouds ({fallbackReq.Coverage:F2})");
        Check.That(fallbackReq.Thickness > 0f && fallbackReq.Wisps > 0f && fallbackReq.DetailErosion > 0f && fallbackReq.EdgeSharpness > 0f,
            "fallback cloud path passes volumetric Thickness, Wisps, EdgeSharpness, and DetailErosion");
        Check.Equal((OptionalSpatialSession)walking, fallbackReq.Session, "fallback cloud path anchors clouds to the walking SpatialSession");

        cloudCalls.Clear();
        sky.HoldTwilight(1f, 0.4f);
        CloudsRequest heldReq = cloudCalls[^1];
        Check.That(MathF.Abs(heldReq.Coverage - 0.4f) < 1e-4f, $"held twilight capture passes exact cloud coverage ({heldReq.Coverage:F2})");
        Check.Equal((OptionalSpatialSession)walking, heldReq.Session, "held twilight capture keeps walking SpatialSession");
        sky.HoldTwilight(-1f, -1f);

        // 3. Glass storm CloudRegion lifecycle: Cumulonimbus, 9-11 km thickness, prismatic rose Glow, Session, clean removal.
        setRegions.Clear();
        removedRegions.Clear();
        const uint stormId = 4242u;
        GlassStormCloud storm = new(stormId, new Vector2(-24_000f, 1_500f), 8_500f, 0.95f, new Vector2(12f, 0f), 1f);
        sky.SetGlassStorms([storm]);
        Check.Equal(1, setRegions.Count, "SetGlassStorms places one CloudRegion");
        CloudRegionRequest placed = setRegions[^1];
        Check.Equal(stormId, placed.Id, "glass storm keeps its front-derived stable Id");
        Check.Equal(CloudKind.Cumulonimbus, placed.Kind, "glass storm uses CloudKind.Cumulonimbus");
        Check.That(placed.Thickness is >= 9_000f and <= 11_000f, $"glass storm thickness is 9-11 km ({placed.Thickness:F0}m)");
        Check.Equal(0f, placed.Rain, "glass storm hangs no water rain shafts");
        Check.That(placed.Glow.X > 0.5f && placed.Glow.Z > 0.5f && placed.Glow.X > placed.Glow.Y && placed.Glow.Z > placed.Glow.Y,
            $"glass storm carries linear prismatic rose inner Glow ({placed.Glow})");
        Check.Equal((OptionalSpatialSession)walking, placed.Session, "glass storm region is anchored to the walking SpatialSession");

        // Underground immediately removes the region; surfacing restores it.
        removedRegions.Clear();
        setRegions.Clear();
        sky.Underground(true, WorldClock.Start);
        Check.That(removedRegions.Contains(stormId) && sky.ActiveCloudRegions.Count == 0,
            "going underground removes active glass storm CloudRegions immediately");
        sky.Underground(false, WorldClock.Start);
        Check.That(setRegions.Any(r => r.Id == stormId) && sky.ActiveCloudRegions.ContainsKey(stormId),
            "surfacing restores active glass storm CloudRegions");

        // Opening the world map removes the region; closing restores it.
        removedRegions.Clear();
        setRegions.Clear();
        sky.Map(true);
        Check.That(removedRegions.Contains(stormId) && sky.ActiveCloudRegions.Count == 0,
            "opening the map removes active glass storm CloudRegions immediately");
        sky.Map(false);
        Check.That(setRegions.Any(r => r.Id == stormId) && sky.ActiveCloudRegions.ContainsKey(stormId),
            "closing the map restores active glass storm CloudRegions");

        // Out of range / ended removes the region cleanly.
        removedRegions.Clear();
        sky.SetGlassStorms([]);
        Check.That(removedRegions.Contains(stormId) && sky.ActiveCloudRegions.Count == 0,
            "clearing out-of-range glass storms removes their CloudRegions cleanly");

        // Dispose removes any still-active regions cleanly.
        removedRegions.Clear();
        sky.SetGlassStorms([storm]);
        sky.Dispose();
        Check.That(removedRegions.Contains(stormId) && sky.ActiveCloudRegions.Count == 0,
            "disposing DayNightSky removes active CloudRegions");
    }

    private static void CheckHorizonWeatherGating(IEngineContext real)
    {
        VolumetricCloudsQuality effectiveClouds = VolumetricCloudsQuality.Off;
        List<CloudsRequest> cloudCalls = [];
        List<CloudRegionRequest> setRegions = [];
        List<uint> removedRegions = [];
        IEngineContext proxy = CloudSpyEngineProxy.Create(real, cloudCalls, setRegions, removedRegions, () => effectiveClouds);

        WorldMap map = CreateFlatMap();
        WeatherField field = new(Seed, 0d, 200_000, 1_800, map.Broad);
        double now = 50d;
        Vector3 player = Vector3.Zero;

        // Summon one distant glass storm (beyond OutsideShare) and one distant sandstorm (beyond OutsideShare).
        field.Summon(WeatherKinds.GlassStorm, -40_000, 0, now);
        field.Summon(WeatherKinds.Sandstorm, 0, -16_000, now);

        IReadOnlyList<GlassStormCloud> published = [];
        using HorizonWeather horizon = new(proxy, map, field, () => now, () => player)
        {
            ToLocal = world => world,
            HoursPerSecond = () => 24d / WorldClock.DaySeconds,
            GlassStormRegions = regions => published = regions,
        };

        // Run enough updates for the budgeted listing to complete.
        for (int i = 0; i < 60 && published.Count == 0; i++)
        {
            horizon.Update(shown: true);
        }

        // 1. Off / flat clouds (or software adapter): backdrop glass curtain & body stay active alongside sand wall.
        Check.That(!horizon.VolumetricCloudsActive, "HorizonWeather reports volumetric off when Effective.VolumetricClouds == Off");
        horizon.UpdateBodies(HorizonBackdrop.ContinentCellMetres, shown: true);
        AppearanceFact[] factsOff = [.. horizon.Facts(HorizonBackdrop.ContinentCellMetres)];
        Check.Equal(2, factsOff.Length, "VolumetricClouds Off keeps both glass storm and sandstorm backdrop curtains");
        Check.That(horizon.Readout().Contains("bodies=1", StringComparison.Ordinal),
            $"VolumetricClouds Off keeps glass storm backdrop cloud body ({horizon.Readout()})");
        Check.Equal(1, published.Count, "HorizonWeather publishes the glass storm volumetric region spec");

        // 2. Low / High volumetric clouds: glass backdrop curtain & body turn off while sandstorm dust wall stays.
        effectiveClouds = VolumetricCloudsQuality.Low;
        Check.That(horizon.VolumetricCloudsActive, "HorizonWeather reports volumetric active for Low");
        horizon.UpdateBodies(HorizonBackdrop.ContinentCellMetres, shown: true);
        AppearanceFact[] factsLow = [.. horizon.Facts(HorizonBackdrop.ContinentCellMetres)];
        Check.Equal(1, factsLow.Length, "VolumetricClouds Low gates off glass storm backdrop curtain while keeping sandstorm wall");
        Check.That(horizon.Readout().Contains("bodies=0", StringComparison.Ordinal),
            $"VolumetricClouds Low lifts glass storm backdrop cloud body ({horizon.Readout()})");

        effectiveClouds = VolumetricCloudsQuality.High;
        horizon.UpdateBodies(HorizonBackdrop.ContinentCellMetres, shown: true);
        AppearanceFact[] factsHigh = [.. horizon.Facts(HorizonBackdrop.ContinentCellMetres)];
        Check.Equal(1, factsHigh.Length, "VolumetricClouds High gates off glass storm backdrop curtain while keeping sandstorm wall");

        // 3. Standing INSIDE the glass storm still publishes its volumetric CloudRegion (does not vanish past OutsideShare).
        player = new Vector3(-40_000f, 60f, 0f);
        now += 0.1;
        for (int i = 0; i < 60; i++) horizon.Update(shown: true);
        Check.Equal(1, published.Count, "glass storm CloudRegion remains published when the player stands inside the storm");

        // 4. Hiding horizon clears published glass storm regions cleanly.
        horizon.Update(shown: false);
        Check.Equal(0, published.Count, "hiding HorizonWeather clears glass storm CloudRegions");
    }

    private static WorldMap CreateFlatMap()
    {
        TerrainConfiguration config = new(Seed, WorldSize);
        MapGrid grid = MapGrid.For(WorldSize);
        float[] elevation = new float[grid.Count];
        float[] temperature = new float[grid.Count];
        float[] moisture = new float[grid.Count];
        float[] hardness = new float[grid.Count];
        float[] discharge = new float[grid.Count];
        bool[] sinks = new bool[grid.Count];
        for (int i = 0; i < grid.Count; i++)
        {
            elevation[i] = (float)Math.Clamp(grid.X(i) < -13_000d ? -12d : 60d, GenerationConstants.MinimumTerrainHeight, WorldMap.MaximumElevation);
        }
        Array.Fill(temperature, 0.55f);
        Array.Fill(moisture, 0.4f);
        Array.Fill(hardness, 0.5f);
        return new WorldMap(config, new MapFields(grid, elevation, temperature, moisture, hardness, discharge, sinks));
    }
}

internal class CloudSpyEngineProxy : DispatchProxy
{
    private IEngineContext real = null!;
    private ICameraViewService cameraView = null!;
    private IRendererSettingsService rendererSettings = null!;

    internal static IEngineContext Create(
        IEngineContext real,
        List<CloudsRequest> cloudCalls,
        List<CloudRegionRequest> setRegions,
        List<uint> removedRegions,
        Func<VolumetricCloudsQuality> effectiveClouds)
    {
        object proxy = Create<IEngineContext, CloudSpyEngineProxy>();
        CloudSpyEngineProxy instance = (CloudSpyEngineProxy)proxy;
        instance.real = real;
        instance.cameraView = CloudSpyCameraViewProxy.Create(real.CameraView, cloudCalls, setRegions, removedRegions);
        instance.rendererSettings = CloudSpyRendererSettingsProxy.Create(real.RendererSettings, effectiveClouds);
        return (IEngineContext)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        if (targetMethod.Name is nameof(IEngineContext.CameraView) or "get_CameraView") return cameraView;
        if (targetMethod.Name is nameof(IEngineContext.RendererSettings) or "get_RendererSettings") return rendererSettings;
        return targetMethod.Invoke(real, args);
    }
}

internal class CloudSpyCameraViewProxy : DispatchProxy
{
    private ICameraViewService real = null!;
    private List<CloudsRequest> cloudCalls = null!;
    private List<CloudRegionRequest> setRegions = null!;
    private List<uint> removedRegions = null!;

    internal static ICameraViewService Create(
        ICameraViewService real,
        List<CloudsRequest> cloudCalls,
        List<CloudRegionRequest> setRegions,
        List<uint> removedRegions)
    {
        object proxy = Create<ICameraViewService, CloudSpyCameraViewProxy>();
        CloudSpyCameraViewProxy instance = (CloudSpyCameraViewProxy)proxy;
        instance.real = real;
        instance.cloudCalls = cloudCalls;
        instance.setRegions = setRegions;
        instance.removedRegions = removedRegions;
        return (ICameraViewService)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        switch (targetMethod.Name)
        {
            case nameof(ICameraViewService.SetClouds) when args is [CloudsRequest req]:
                cloudCalls.Add(req);
                break;
            case nameof(ICameraViewService.SetCloudRegion) when args is [CloudRegionRequest region]:
                setRegions.Add(region);
                break;
            case nameof(ICameraViewService.RemoveCloudRegion) when args is [CloudRegionRemoval removal]:
                removedRegions.Add(removal.Id);
                break;
        }
        return targetMethod.Invoke(real, args);
    }
}

internal class CloudSpyRendererSettingsProxy : DispatchProxy
{
    private IRendererSettingsService real = null!;
    private Func<VolumetricCloudsQuality> effectiveClouds = null!;

    internal static IRendererSettingsService Create(IRendererSettingsService real, Func<VolumetricCloudsQuality> effectiveClouds)
    {
        object proxy = Create<IRendererSettingsService, CloudSpyRendererSettingsProxy>();
        CloudSpyRendererSettingsProxy instance = (CloudSpyRendererSettingsProxy)proxy;
        instance.real = real;
        instance.effectiveClouds = effectiveClouds;
        return (IRendererSettingsService)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        if (targetMethod.Name == nameof(IRendererSettingsService.Read))
        {
            RendererSettingsReadout read = real.Read();
            VolumetricCloudsQuality quality = effectiveClouds();
            return read with { Effective = read.Effective with { VolumetricClouds = quality } };
        }
        return targetMethod.Invoke(real, args);
    }
}
