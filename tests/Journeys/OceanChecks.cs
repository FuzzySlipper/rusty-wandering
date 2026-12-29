using System.Numerics;
using System.Reflection;
using System.Text;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;
using Lake = CraftSurvive.Game.Modules.WorldGen.Lake;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Headless <see cref="EngineTestHost"/> integration checks for Wandering's Engine sea adoption (#12715):
/// <list type="bullet">
/// <item><see cref="WorldOcean"/> lifecycle, coast windowing, <c>engine.Ocean.SetConditions</c> from wind, and <c>engine.Ocean.Sample</c> waves.</item>
/// <item><see cref="WorldOrigin"/> rebase invariance: sampling the same world sea coordinate before and after rebasing stays exact.</item>
/// <item><see cref="WaterSurfaces"/> sea omission when <c>engine.Ocean</c> is active vs calm <c>MaterialWater</c> fallback when <c>seaWaves</c> is off or refused, while preserving inland lakes and frozen ice.</item>
/// <item><see cref="BoatFloat"/> buoyancy and <see cref="PlayerWaterProbe"/> swimming on <c>engine.Ocean.Sample</c> with calm rest-level wading thresholds.</item>
/// <item>Scene visibility hiding (world map / separate space) and <see cref="DayNightSky.Submerged"/> native-ocean underwater light preservation vs legacy murk veil.</item>
/// </list>
/// </summary>
internal static class OceanChecks
{
    private const ulong Seed = 0x12715UL;
    private const int WorldSize = 4096;

    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "craft-ocean-checks-" + Guid.NewGuid().ToString("N"));
        try
        {
            using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions
            {
                PersistenceRoot = root,
                Content = Expedition.LoadContent(),
            });
            host.Call(real =>
            {
                CheckLiveOceanCoastSamplingRebaseAndFallback(real);
                CheckStreamingCoastWindowInlandToCoast(real);
                CheckOceanRefusalGracefulFallback(real);
                CheckDayNightSkyNativeOceanUnderwater(real);
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void CheckLiveOceanCoastSamplingRebaseAndFallback(IEngineContext engine)
    {
        WorldMap map = CreateCoastalMapWithLake();
        TerrainConfiguration config = map.Configuration;
        WorldFrame frame = new();
        ProductStore store = new(engine);
        ProductUiPublisher ui = new(engine);
        ProductContent content = BuildContent(engine);
        using TerrainWorld terrain = new(engine, content, config, frame, store, ui, map);
        terrain.Start();

        Check.That(terrain.Ocean.IsActive && terrain.Ocean.IsShown,
            $"coastal world activates and shows engine.Ocean immediately ({terrain.Ocean.Readout()})");
        Check.Equal(RendererSettingRefusal.None, terrain.Ocean.Refusal, "headless host supports ocean (Refusal == None)");

        // 1. Open sea coordinate (-800, 0) has Share == 1 and wave sampling works.
        const double SeaX = -800, SeaZ = 0;
        Check.That(terrain.Ocean.ShareAt(SeaX, SeaZ) >= 0.99f,
            $"open sea coordinate has share ~1 ({terrain.Ocean.ShareAt(SeaX, SeaZ):F2})");
        terrain.Sea.HeldWind = 2;
        terrain.AdvanceSea(0.1, 0, 0, Vector2.UnitX, new Vector3((float)SeaX, 3f, (float)SeaZ));
        WorldOceanSample calmSample = terrain.Ocean.SampleAt(SeaX, WaterRules.SeaSurface, SeaZ);
        Check.That(calmSample.Active && calmSample.Wet && calmSample.Share >= 0.99f && double.IsFinite(calmSample.SurfaceWorldY),
            $"calm open sea returns wet active OceanSample (y={calmSample.SurfaceWorldY:F2}, share={calmSample.Share:F2})");

        // 2. Raising weather wind to a gale raises OceanConditions and drives wave motion over stepped time.
        terrain.Sea.HeldWind = 18;
        terrain.AdvanceSea(0.05, 0.1, 1.0, Vector2.UnitX, new Vector3((float)SeaX, 3f, (float)SeaZ));
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity, maxSpeed = 0;
        for (int step = 0; step < 30; step++)
        {
            terrain.AdvanceSea(0.25, 0.1, 1.0, Vector2.UnitX, new Vector3((float)SeaX, 3f, (float)SeaZ));
            WorldOceanSample s = terrain.Ocean.SampleAt(SeaX, WaterRules.SeaSurface, SeaZ);
            minY = Math.Min(minY, s.SurfaceWorldY);
            maxY = Math.Max(maxY, s.SurfaceWorldY);
            maxSpeed = Math.Max(maxSpeed, double.Hypot(s.Velocity.X, s.Velocity.Z));
        }

        double waveSpan = maxY - minY;
        Check.That(waveSpan > 0.25 && maxSpeed > 0.1,
            $"gale wind produces lively engine.Ocean wave motion and orbital carry (span={waveSpan:F2}m, maxVel={maxSpeed:F2}m/s)");

        // 3. WorldOrigin rebase invariance: rebasing the SpatialSession must keep exact world surface height and share!
        WorldOceanSample beforeRebase = terrain.Ocean.SampleAt(SeaX, WaterRules.SeaSurface, SeaZ);
        using (WorldOriginPrepared prepared = engine.WorldOrigin.Prepare(new WorldOriginPrepareRequest(
            terrain.Session, -768, 0, 256, Array.Empty<WorldOriginEntityRow>())))
        {
            _ = engine.WorldOrigin.Commit(new WorldOriginCommitRequest(prepared));
        }

        frame.Commit(-768, 0, 256);
        WorldOceanSample afterRebase = terrain.Ocean.SampleAt(SeaX, WaterRules.SeaSurface, SeaZ);
        Check.That(Math.Abs(afterRebase.SurfaceWorldY - beforeRebase.SurfaceWorldY) < 0.005
            && Math.Abs(afterRebase.Share - beforeRebase.Share) < 0.005f,
            $"WorldOrigin rebase preserves exact ocean surface ({beforeRebase.SurfaceWorldY:F4} -> {afterRebase.SurfaceWorldY:F4}, share {beforeRebase.Share:F3} -> {afterRebase.Share:F3})");

        // 4. WaterSurfaces omits liquid sea water when engine.Ocean is active, while keeping inland lake water and frozen ice!
        for (int i = 0; i < 40; i++) terrain.SynchronizeAround(new VoxelAddress((long)SeaX, 3, (long)SeaZ));
        Check.Equal(0, terrain.WaterFacts.Length,
            $"WaterSurfaces omits open-sea quads when engine.Ocean is active ({terrain.WaterReadout()})");

        // Move to the inland lake at (700, 0): WaterSurfaces MUST still draw it!
        Lake? inlandLake = map.Lakes.FirstOrDefault();
        Check.That(inlandLake is not null, "synthetic coastal map contains an inland lake");
        if (inlandLake is not null)
        {
            double lakeX = map.Grid.X(inlandLake.Nodes[0]), lakeZ = map.Grid.Z(inlandLake.Nodes[0]);
            Check.That(terrain.Ocean.ShareAt(lakeX, lakeZ) == 0f,
                $"inland lake has ocean share == 0 ({terrain.Ocean.ShareAt(lakeX, lakeZ):F2})");
            for (int i = 0; i < 40; i++) terrain.SynchronizeAround(new VoxelAddress((long)lakeX, 20, (long)lakeZ));
            Check.That(terrain.WaterFacts.Length > 0,
                $"WaterSurfaces draws inland lake water while engine.Ocean is active ({terrain.WaterReadout()})");

            // Freeze the lake via IWaterStage -> ice quads and collision must be built and kept!
            terrain.Water.Stages = new FrozenLakeStage(inlandLake.Id);
            terrain.RefreshWater([]);
            for (int i = 0; i < 40; i++) terrain.SynchronizeAround(new VoxelAddress((long)lakeX, 20, (long)lakeZ));
            Check.That(terrain.IcePatches > 0 && terrain.WaterReadout().Contains("iceQuads=", StringComparison.Ordinal)
                && !terrain.WaterReadout().Contains("iceQuads=0 ", StringComparison.Ordinal),
                $"frozen lake retains IceLook sheet and walking collision ({terrain.WaterReadout()})");
            terrain.Water.Stages = null;
        }

        // 5. BoatFloat rides engine.Ocean.Sample waves and orbital current at sea, and stays calm on inland lakes.
        BoatFloat seaBoat = new(Boats.Canoe, SeaX, SeaZ, 0) { Moored = false };
        FloatWater SeaWaterAt(double x, double z)
        {
            WaterSample ws = terrain.Water.Sample(x, z);
            (double lift, double curX, double curZ, _) = terrain.WaveState(x, ws.Top, z, ws);
            return new(ws.Top, ws.Depth, curX, curZ, ws.Ice, lift);
        }
        double boatPitchMax = 0, boatHeaveMax = 0;
        for (int step = 0; step < 30; step++)
        {
            terrain.AdvanceSea(0.1, 0.1, 1.0, Vector2.UnitX, new Vector3((float)SeaX, 3f, (float)SeaZ));
            seaBoat.Step(0.1, SeaWaterAt, Vector2.Zero, laden: false);
            boatPitchMax = Math.Max(boatPitchMax, Math.Abs(seaBoat.Pitch));
            boatHeaveMax = Math.Max(boatHeaveMax, Math.Abs(seaBoat.Heave));
        }
        Check.That(boatPitchMax > 0.002 || boatHeaveMax > 0.05,
            $"BoatFloat rides engine.Ocean waves (maxPitch={boatPitchMax * 180 / Math.PI:F2}deg, maxHeave={boatHeaveMax:F2}m/s)");

        // 6. PlayerWaterProbe uses calm rest level for wading/swimming entry, while riding ocean waves & carry when swimming.
        PlayerWaterProbe probe = new(engine);
        PlayerWorldPosition aboveCalm = PlayerWorldPosition.FromWorld(SeaX, WaterRules.SeaSurface + PlayerBody.EyeOffset(CharacterStance.Standing) + 0.15, SeaZ);
        bool swimsAboveCalm = probe.TrySwim(terrain.Session, aboveCalm, frame.ToLocal((float)aboveCalm.WorldX, (float)aboveCalm.WorldY, (float)aboveCalm.WorldZ),
            CharacterStance.Standing, out _, terrain.Water, terrain.WaveState);
        Check.That(!swimsAboveCalm, "feet above calm sea level do not jitter into swimming on passing waves");

        PlayerWorldPosition inSea = PlayerWorldPosition.FromWorld(SeaX, WaterRules.SeaSurface + 0.5, SeaZ);
        bool swimsInSea = probe.TrySwim(terrain.Session, inSea, frame.ToLocal((float)inSea.WorldX, (float)inSea.WorldY, (float)inSea.WorldZ),
            CharacterStance.Standing, out CharacterMovementRequest swimMove, terrain.Water, terrain.WaveState);
        Check.That(swimsInSea && swimMove.Mode == CharacterMovementMode.Swimming && probe.LastOceanShare >= 0.99f,
            $"swimmer in open sea receives engine.Ocean swim volume and share ({probe.LastOceanShare:F2})");

        // 7. Visibility hiding (world map and separate space) hides engine.Ocean without dropping IsActive or rebuilding coast.
        terrain.SetMapOpen(true);
        Check.That(terrain.Ocean.IsActive && !terrain.Ocean.IsShown, "opening map hides engine.Ocean while keeping coast active");
        terrain.SetMapOpen(false);
        Check.That(terrain.Ocean.IsShown, "closing map shows engine.Ocean immediately");
        terrain.DrawOpenWorld(false);
        Check.That(terrain.Ocean.IsActive && !terrain.Ocean.IsShown, "entering a separate space hides engine.Ocean");
        terrain.DrawOpenWorld(true);
        Check.That(terrain.Ocean.IsShown, "returning to open world shows engine.Ocean again");

        // 8. Disabling SeaWavesEnabled falls back cleanly to calm MaterialWater sea drawn by WaterSurfaces.
        terrain.SeaWavesEnabled = false;
        Check.That(!terrain.Ocean.IsActive && !terrain.Ocean.IsShown, "SeaWavesEnabled=false disables engine.Ocean");
        Check.Equal(0d, terrain.WaveLift(SeaX, SeaZ, terrain.Water.Sample(SeaX, SeaZ)), "WaveLift is 0 when SeaWavesEnabled=false");
        for (int i = 0; i < 40; i++) terrain.SynchronizeAround(new VoxelAddress((long)SeaX, 3, (long)SeaZ));
        Check.That(terrain.WaterFacts.Length > 0,
            $"WaterSurfaces draws calm MaterialWater sea when SeaWavesEnabled=false ({terrain.WaterReadout()})");

        // Re-enabling SeaWavesEnabled restores engine.Ocean and drops flat sea quads again.
        terrain.SeaWavesEnabled = true;
        Check.That(terrain.Ocean.IsActive && terrain.Ocean.IsShown, "SeaWavesEnabled=true restores engine.Ocean");
        for (int i = 0; i < 40; i++) terrain.SynchronizeAround(new VoxelAddress((long)SeaX, 3, (long)SeaZ));
        Check.Equal(0, terrain.WaterFacts.Length, "re-enabling engine.Ocean clears calm sea quads again");
    }

    private static void CheckStreamingCoastWindowInlandToCoast(IEngineContext engine)
    {
        // A 16 km world (> WholeWorldLimitMetres = 8192) uses snapped streaming coast windows rather than a whole-world grid.
        const int LargeSize = 16_384;
        WorldMap map = CreateLargeCoastalMap(LargeSize);
        WorldFrame frame = new();
        ProductStore store = new(engine);
        ProductUiPublisher ui = new(engine);
        ProductContent content = BuildContent(engine);
        using TerrainWorld terrain = new(engine, content, map.Configuration, frame, store, ui, map);
        terrain.Start();

        // Start far inland at (+4000, 0): fast border pre-scan sees no sea -> engine.Ocean stays inactive & hidden.
        Vector3 inlandPos = new(4000f, 36f, 0f);
        terrain.AdvanceSea(0.1, 0, 0.2, Vector2.UnitX, inlandPos);
        Check.That(terrain.Ocean.Coast is { Window.WholeWorld: false, HasSea: false }
            && !terrain.Ocean.IsActive && !terrain.Ocean.IsShown,
            $"large-world inland position uses streaming window with HasSea=false ({terrain.Ocean.Readout()})");

        // Travel to the western coast (-3500, 0): background coast recenter finds open sea -> activates and shows engine.Ocean.
        Vector3 coastPos = new(-3500f, 4f, 0f);
        terrain.AdvanceSea(0.1, 0, 0.6, Vector2.UnitX, coastPos);
        terrain.Ocean.WaitForPendingCoast();
        Check.That(terrain.Ocean.Coast is { Window.WholeWorld: false, HasSea: true }
            && terrain.Ocean.IsActive && terrain.Ocean.IsShown,
            $"traveling from inland to coast activates streaming engine.Ocean ({terrain.Ocean.Readout()})");
        WorldOceanSample sample = terrain.Ocean.SampleAt(-4500, WaterRules.SeaSurface, 0);
        Check.That(sample.Active && sample.Wet && sample.Share >= 0.99f,
            $"streamed coastal window samples live open-sea waves (share={sample.Share:F2}, y={sample.SurfaceWorldY:F2})");

        // Travel back inland (+4000, 0): streaming window drops sea and hides engine.Ocean cleanly.
        terrain.AdvanceSea(0.1, 0, 0.2, Vector2.UnitX, inlandPos);
        terrain.Ocean.WaitForPendingCoast();
        Check.That(!terrain.Ocean.IsActive && !terrain.Ocean.IsShown && terrain.Ocean.Coast is { HasSea: false },
            $"returning inland deactivates and hides streaming engine.Ocean ({terrain.Ocean.Readout()})");
    }

    private static WorldMap CreateLargeCoastalMap(int size)
    {
        TerrainConfiguration config = new(Seed + 1, size);
        MapGrid grid = MapGrid.For(size);
        float[] elevation = new float[grid.Count];
        float[] temperature = new float[grid.Count];
        float[] moisture = new float[grid.Count];
        float[] hardness = new float[grid.Count];
        float[] discharge = new float[grid.Count];
        bool[] sinks = new bool[grid.Count];

        for (int i = 0; i < grid.Count; i++)
        {
            double x = grid.X(i);
            double h = x < -3200 ? GenerationConstants.MinimumTerrainHeight
                : x < -2600 ? GenerationConstants.MinimumTerrainHeight + (((x + 3200) / 600.0) * 38.0)
                : 36.0;
            elevation[i] = (float)Math.Clamp(h, GenerationConstants.MinimumTerrainHeight, WorldMap.MaximumElevation);
            temperature[i] = 0.55f;
            moisture[i] = 0.5f;
            hardness[i] = 0.5f;
            discharge[i] = 1f;
        }

        return new WorldMap(config, new MapFields(grid, elevation, temperature, moisture, hardness, discharge, sinks));
    }

    private static void CheckOceanRefusalGracefulFallback(IEngineContext real)
    {
        IEngineContext refusing = OceanRefusalEngineProxy.Create(real, RendererSettingRefusal.NoComputeShaders);
        WorldMap map = CreateCoastalMapWithLake();
        WorldFrame frame = new();
        ProductStore store = new(refusing);
        ProductUiPublisher ui = new(refusing);
        ProductContent content = BuildContent(refusing);
        using TerrainWorld terrain = new(refusing, content, map.Configuration, frame, store, ui, map);
        terrain.Start();

        Check.Equal(RendererSettingRefusal.NoComputeShaders, terrain.Ocean.Refusal, "WorldOcean records RendererSettingRefusal.NoComputeShaders");
        Check.That(!terrain.Ocean.IsActive && !terrain.Ocean.IsShown, "WorldOcean stays inactive and hidden when GPU refuses compute shaders");

        const long SeaX = -800, SeaZ = 0;
        for (int i = 0; i < 40; i++) terrain.SynchronizeAround(new VoxelAddress(SeaX, 3, SeaZ));
        Check.That(terrain.WaterFacts.Length > 0,
            $"WaterSurfaces falls back to calm MaterialWater sea on OceanRefusal ({terrain.WaterReadout()})");
    }

    private static void CheckDayNightSkyNativeOceanUnderwater(IEngineContext real)
    {
        List<float> skyLightCalls = [];
        List<FogRequest> fogCalls = [];
        IEngineContext spy = SkySpyEngineProxy.Create(real, skyLightCalls, fogCalls);
        using DayNightSky sky = new(spy, () => Vector3.Zero);

        // Native ocean underwater keeps ViewSubmerged=true and stops precipitation, while skipping opaque WaterMurk veil & zero SkyLight.
        skyLightCalls.Clear();
        fogCalls.Clear();
        sky.Submerged(below: true, nativeOcean: true);
        sky.Show(WorldClock.Start);
        Check.That(sky.ViewSubmerged && !sky.UsesLegacyUnderwaterVeil, "native ocean underwater keeps ViewSubmerged without legacy murk veil");
        Check.Equal(0u, sky.Falling.Drops, "precipitation stops under engine.Ocean");
        Check.That(skyLightCalls.Count > 0 && skyLightCalls[^1] > 0.1f,
            $"native ocean underwater preserves SkyLight for Snell's window and sun shafts ({(skyLightCalls.Count > 0 ? skyLightCalls[^1] : -1f):F2})");

        // Inland / fallback calm water underwater enables the legacy murk veil and zeros SkyLight.
        skyLightCalls.Clear();
        sky.Submerged(below: true, nativeOcean: false);
        sky.Show(WorldClock.Start);
        Check.That(sky.ViewSubmerged && sky.UsesLegacyUnderwaterVeil, "inland underwater activates legacy murk veil");
        Check.That(skyLightCalls.Count > 0 && skyLightCalls[^1] == 0f,
            "inland underwater zeros SkyLight under opaque murk veil");

        // Surfacing restores normal sky.
        skyLightCalls.Clear();
        sky.Submerged(below: false);
        sky.Show(WorldClock.Start);
        Check.That(!sky.ViewSubmerged && !sky.UsesLegacyUnderwaterVeil && skyLightCalls.Count > 0 && skyLightCalls[^1] > 0.1f,
            "surfacing restores open sky light cleanly");
    }

    /// <summary>Builds a deterministic 4 km coastal map: deep sea on the west, sloping shore near x=0, hills + enclosed lake on the east.</summary>
    private static WorldMap CreateCoastalMapWithLake()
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
            double x = grid.X(i), z = grid.Z(i);
            // West half: open sea at MinimumTerrainHeight (-2). East half: gentle coast rising to a 36 m plateau
            // with an enclosed lake bowl centered at (700, 0).
            double h;
            if (x < -120) h = GenerationConstants.MinimumTerrainHeight;
            else if (x < 300) h = GenerationConstants.MinimumTerrainHeight + (((x + 120) / 420.0) * 38.0);
            else h = 36.0;

            double distLake = double.Hypot(x - 700, z);
            if (distLake < 260)
            {
                double t = 1.0 - (distLake / 260.0);
                h -= t * t * 18.0; // depresses center from 36 down to 18 -> forms an enclosed lake!
                if (distLake < 120) sinks[i] = true;
            }

            elevation[i] = (float)Math.Clamp(h, GenerationConstants.MinimumTerrainHeight, WorldMap.MaximumElevation);
            temperature[i] = 0.55f;
            moisture[i] = 0.6f;
            hardness[i] = 0.5f;
            discharge[i] = distLake < 180 ? 25f : 1f;
        }

        return new WorldMap(config, new MapFields(grid, elevation, temperature, moisture, hardness, discharge, sinks));
    }

    private static ProductContent BuildContent(IEngineContext engine) =>
        new(Expedition.LoadContent().Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray(), engine.Content);

    private sealed class FrozenLakeStage(int lakeId) : IWaterStage
    {
        public ReachStage? At(int reach) => null;
        public bool LakeIce(Lake lake) => lake.Id == lakeId;
    }
}

internal class OceanRefusalEngineProxy : DispatchProxy
{
    private IEngineContext real = null!;
    private IRendererSettingsService rendererSettings = null!;

    internal static IEngineContext Create(IEngineContext real, RendererSettingRefusal oceanRefusal)
    {
        object proxy = Create<IEngineContext, OceanRefusalEngineProxy>();
        OceanRefusalEngineProxy instance = (OceanRefusalEngineProxy)proxy;
        instance.real = real;
        instance.rendererSettings = OceanRefusalSettingsProxy.Create(real.RendererSettings, oceanRefusal);
        return (IEngineContext)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        if (targetMethod.Name is nameof(IEngineContext.RendererSettings) or "get_RendererSettings") return rendererSettings;
        return targetMethod.Invoke(real, args);
    }
}

internal class OceanRefusalSettingsProxy : DispatchProxy
{
    private IRendererSettingsService real = null!;
    private RendererSettingRefusal oceanRefusal;

    internal static IRendererSettingsService Create(IRendererSettingsService real, RendererSettingRefusal oceanRefusal)
    {
        object proxy = Create<IRendererSettingsService, OceanRefusalSettingsProxy>();
        OceanRefusalSettingsProxy instance = (OceanRefusalSettingsProxy)proxy;
        instance.real = real;
        instance.oceanRefusal = oceanRefusal;
        return (IRendererSettingsService)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        if (targetMethod.Name == nameof(IRendererSettingsService.Read))
        {
            return real.Read() with { OceanRefusal = oceanRefusal };
        }

        return targetMethod.Invoke(real, args);
    }
}

internal class SkySpyEngineProxy : DispatchProxy
{
    private IEngineContext real = null!;
    private ICameraViewService cameraView = null!;

    internal static IEngineContext Create(IEngineContext real, List<float> skyLightCalls, List<FogRequest> fogCalls)
    {
        object proxy = Create<IEngineContext, SkySpyEngineProxy>();
        SkySpyEngineProxy instance = (SkySpyEngineProxy)proxy;
        instance.real = real;
        instance.cameraView = SkySpyCameraViewProxy.Create(real.CameraView, skyLightCalls, fogCalls);
        return (IEngineContext)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        if (targetMethod.Name is nameof(IEngineContext.CameraView) or "get_CameraView") return cameraView;
        return targetMethod.Invoke(real, args);
    }
}

internal class SkySpyCameraViewProxy : DispatchProxy
{
    private ICameraViewService real = null!;
    private List<float> skyLightCalls = null!;
    private List<FogRequest> fogCalls = null!;

    internal static ICameraViewService Create(ICameraViewService real, List<float> skyLightCalls, List<FogRequest> fogCalls)
    {
        object proxy = Create<ICameraViewService, SkySpyCameraViewProxy>();
        SkySpyCameraViewProxy instance = (SkySpyCameraViewProxy)proxy;
        instance.real = real;
        instance.skyLightCalls = skyLightCalls;
        instance.fogCalls = fogCalls;
        return (ICameraViewService)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        switch (targetMethod.Name)
        {
            case nameof(ICameraViewService.SetSkyLight) when args is [SkyLightRequest skyLight]:
                skyLightCalls.Add(skyLight.Intensity);
                break;
            case nameof(ICameraViewService.SetFog) when args is [FogRequest fog]:
                fogCalls.Add(fog);
                break;
        }

        return targetMethod.Invoke(real, args);
    }
}
