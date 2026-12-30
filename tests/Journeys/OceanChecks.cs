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
using RustyWorlds.Moving;
using RustyWorlds.Walking;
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
                CheckCoastalBankFloodAndRecession(real);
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

        // 6. PlayerWaterProbe + shared InWater use calm rest level for wading/swimming entry, while riding ocean waves & carry when swimming (#12715, #13244).
        PlayerWaterProbe probe = new(engine);
        float standingHalf = PlayerBody.Height(CharacterStance.Standing) * 0.5f;
        PlayerWorldPosition aboveCalm = PlayerWorldPosition.FromWorld(SeaX, WaterRules.SeaSurface + standingHalf + 0.15, SeaZ);
        bool swimsAboveCalm = probe.TrySwim(terrain.Session, aboveCalm, frame.ToLocal((float)aboveCalm.WorldX, (float)aboveCalm.WorldY, (float)aboveCalm.WorldZ),
            CharacterStance.Standing, out _, terrain.Water, terrain.WaveState);
        Check.That(!swimsAboveCalm, "feet above calm sea level do not jitter into swimming on passing waves");

        PlayerWorldPosition inSea = PlayerWorldPosition.FromWorld(SeaX, WaterRules.SeaSurface + 0.5, SeaZ);
        Vector3 inSeaLocal = frame.ToLocal((float)inSea.WorldX, (float)inSea.WorldY, (float)inSea.WorldZ);
        bool swimsInSea = probe.TrySwim(terrain.Session, inSea, inSeaLocal,
            CharacterStance.Standing, out CharacterMovementRequest swimMove, terrain.Water, terrain.WaveState);
        Check.That(swimsInSea && swimMove.Mode == CharacterMovementMode.Swimming && probe.LastOceanShare >= 0.99f,
            $"swimmer in open sea receives engine.Ocean swim volume and share ({probe.LastOceanShare:F2})");

        WaterFact seaFact = probe.Probe(terrain.Session, inSea, inSeaLocal, CharacterStance.Standing, wasSwimming: true, leavesWater: false, terrain.Water, terrain.WaveState);
        InWater seaSwim = PlayerSwimming.Create(() => Modules.Rpg.CharacterAttributes.Starting);
        SwimPlan seaPlan = seaSwim.Prepare(seaFact, inSeaLocal - (Vector3.UnitY * standingHalf), new BodySize(PlayerConstants.CapsuleRadius, PlayerBody.Height(CharacterStance.Standing)),
            verticalIntent: 0f, (float)PlayerConstants.ControllerStepSeconds, PlayerBody.AtRest(inSeaLocal));
        Check.That(seaPlan.Swimming && seaPlan.Movement.Mode == CharacterMovementMode.Swimming && seaFact.Present && seaFact.Depth > PlayerSwimming.WadeDepth,
            $"shared InWater swims cleanly in open sea with ocean wave surface ({seaFact.LiveSurface:F2}, depth={seaFact.Depth:F2})");

        // R13244-2: production PlayerController.SampleLiveWater + InWater.Prepare allocates 0 bytes on both dry inland ground and live ocean waves!
        using (PlayerController allocController = new(engine, terrain, frame, store, ui, new Modules.Feedback.Cues()))
        {
            allocController.Start();
            BodySize allocBody = new(PlayerConstants.CapsuleRadius, PlayerBody.Height(CharacterStance.Standing));
            CharacterMotion allocRest = PlayerBody.AtRest(inSeaLocal);
            // Dry inland ground (x=400, z=500 is dry 36 m highland well outside the (700, 0) lake bowl).
            Check.That(allocController.Teleport(400d, terrain.GroundAt(400d, 500d) + 2d, 500d) is not null,
                "R13244-2: allocController teleports onto dry highland");
            WaterFact drySample = default;
            for (int i = 0; i < 4; i++)
            {
                drySample = allocController.SampleLiveWater(wasSwimming: false);
                _ = seaSwim.Prepare(drySample, allocController.LocalPosition, allocBody, 0f, (float)PlayerConstants.ControllerStepSeconds, allocRest);
            }
            Check.That(!drySample.Present, "R13244-2: dry highland probe returns Dry WaterFact");
            long beforeDry = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 120; i++)
            {
                WaterFact wf = allocController.SampleLiveWater(wasSwimming: false);
                _ = seaSwim.Prepare(wf, allocController.LocalPosition, allocBody, 0f, (float)PlayerConstants.ControllerStepSeconds, allocRest);
            }
            long dryAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeDry;
            Check.Equal(0L, dryAlloc, $"R13244-2: production PlayerController.SampleLiveWater allocates zero bytes on dry ground (allocated {dryAlloc})");

            // Active ocean wave sampling at open sea (-800, 0).
            Check.That(allocController.Teleport(SeaX, WaterRules.SeaSurface + 0.5, SeaZ) is not null,
                "R13244-2: allocController teleports into open ocean");
            WaterFact oceanSample = default;
            for (int i = 0; i < 4; i++)
            {
                oceanSample = allocController.SampleLiveWater(wasSwimming: true);
                _ = seaSwim.Prepare(oceanSample, allocController.LocalPosition, allocBody, 0f, (float)PlayerConstants.ControllerStepSeconds, allocRest);
            }
            Check.That(oceanSample.Present && oceanSample.Depth > PlayerSwimming.WadeDepth,
                $"R13244-2: open ocean probe exercises WaveState on live ocean (depth={oceanSample.Depth:F2})");
            long beforeOcean = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 120; i++)
            {
                WaterFact wf = allocController.SampleLiveWater(wasSwimming: true);
                _ = seaSwim.Prepare(wf, allocController.LocalPosition, allocBody, 0f, (float)PlayerConstants.ControllerStepSeconds, allocRest);
            }
            long oceanAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeOcean;
            Check.Equal(0L, oceanAlloc, $"R13244-2: production PlayerController.SampleLiveWater allocates zero bytes on live ocean waves (allocated {oceanAlloc})");
        }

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

    /// <summary>
    /// Regression check for R12715-1: a full-share coastal bank (above calm sea within <see cref="OceanCoast.RunsUp"/>)
    /// and adjacent coastal shallow must flood visibly at their staged flood level in near water, far field, and WaveState,
    /// then return cleanly to <c>engine.Ocean</c> coverage after recession.
    /// </summary>
    private static void CheckCoastalBankFloodAndRecession(IEngineContext engine)
    {
        WorldMap map = CreateCoastalMapWithLake();
        WorldFrame frame = new();
        ProductStore store = new(engine);
        ProductUiPublisher ui = new(engine);
        ProductContent content = BuildContent(engine);
        using TerrainWorld terrain = new(engine, content, map.Configuration, frame, store, ui, map);
        terrain.Start();

        // Find a real dry coastal bank column (2.2 <= drawnGround <= 3.0) that FindSea gave full static share == 1,
        // and an adjacent wet coastal shallow column (drawnGround < 1.8, ocean wet, share == 1).
        double bankX = double.NaN, bankDrawn = double.NaN;
        double shallowX = double.NaN;
        for (int x = -140; x <= 40; x++)
        {
            double drawn = terrain.Recipe.ContinuousHeightAt(x, 0) + TerrainConstants.GroundTopFace;
            float share = terrain.Ocean.ShareAt(x, 0);
            if (double.IsNaN(shallowX) && drawn < WaterRules.SeaSurface - 0.3 && share >= 0.99f)
                shallowX = x;
            if (double.IsNaN(bankX) && drawn >= WaterRules.SeaSurface + 0.25 && drawn <= WaterRules.SeaSurface + 1.0 && share >= 0.99f)
            {
                bankX = x;
                bankDrawn = drawn;
            }
        }

        Check.That(!double.IsNaN(bankX) && !double.IsNaN(shallowX),
            $"found full-share coastal bank (x={bankX:F0}, drawn={bankDrawn:F2}) and wet coastal shallow (x={shallowX:F0}, R12715-1)");
        terrain.Sea.HeldWind = 4;
        terrain.AdvanceSea(0.1, 0, 0.2, Vector2.UnitX, new Vector3((float)bankX, 4f, 0f));

        // 1. Before flood: near WaterSurfaces omits ocean & dry bank on the coastal bank tile; FarField keeps bank dry and sea omitted for engine.Ocean.
        void SyncAllTiles()
        {
            for (int i = 0; i < 160; i++)
            {
                terrain.SynchronizeAround(new VoxelAddress((long)bankX, 4, 0));
                string r = terrain.WaterReadout();
                if (r.Contains("waterTiles=25 ", StringComparison.Ordinal) && r.Contains("stale=0 ", StringComparison.Ordinal))
                    break;
            }
        }

        SyncAllTiles();
        int baselineTiles = terrain.WaterFacts.Length;
        Check.That(terrain.WaterTileElevationRangeAt(bankX, 0) is null && terrain.WaterTileElevationRangeAt(shallowX, 0) is null,
            $"before flood, coastal bank and shallow tiles draw no near-water mesh under engine.Ocean ({terrain.WaterReadout()}, R12715-1)");
        var farBankBefore = terrain.SampleFarWaterColumn(bankX, 0);
        var farShallowBefore = terrain.SampleFarWaterColumn(shallowX, 0);
        Check.That(farBankBefore is { } fb0 && fb0.WaterTop <= fb0.Ground && !fb0.OceanSea,
            $"FarField sees calm dry coastal bank before flood (ground={farBankBefore?.Ground:F2}, top={farBankBefore?.WaterTop:F2}, R12715-1)");
        Check.That(farShallowBefore is { } fs0 && fs0.OceanSea && double.IsNegativeInfinity(fs0.WaterTop),
            $"FarField omits calm coastal shallow for engine.Ocean before flood (oceanSea={farShallowBefore?.OceanSea}, R12715-1)");

        // 2. Flood the coastal bank and adjacent shallow to FloodLevel = 3.5 (> bank ~2.5 and calm sea 2.0).
        const double FloodLevel = 3.5d;
        double minX = Math.Min(shallowX, bankX) - 48d;
        double maxX = Math.Max(shallowX, bankX) + 48d;
        CoastalFloodStage floodStage = new(minX, maxX, -48d, 48d) { FloodLevel = FloodLevel };
        WaterBounds floodBounds = new(minX, -48d, maxX, 48d);
        terrain.Water.Stages = floodStage;
        terrain.RefreshWater([floodBounds]);

        WaterSample bankFlood = terrain.Water.Sample(bankX, 0);
        Check.That(bankFlood.Wet && bankFlood.Body == WaterBody.River && Math.Abs(bankFlood.Top - FloodLevel) < 1e-6,
            $"WaterModel.Sample returns winning river flood at {FloodLevel:F1} m on coastal bank (wet={bankFlood.Wet}, body={bankFlood.Body}, top={bankFlood.Top:F2}, R12715-1)");

        // Near water: WaterSurfaces MUST visibly draw the flooded coastal bank at ~3.5 m!
        SyncAllTiles();
        (float MinY, float MaxY)? bankTileRange = terrain.WaterTileElevationRangeAt(bankX, 0);
        Check.That(terrain.WaterFacts.Length > baselineTiles && bankTileRange is { } range && MathF.Abs(range.MaxY - (float)FloodLevel) < 0.05f,
            $"WaterSurfaces draws coastal bank flood visibly at staged {FloodLevel:F1} m (tiles={terrain.WaterFacts.Length}, bankTile={bankTileRange?.MinY:F2}..{bankTileRange?.MaxY:F2}, R12715-1)");

        // Far field: FarField MUST keep winning FloodLevel=3.5 on both bank and flooded coastal shallow!
        var farBankFlood = terrain.SampleFarWaterColumn(bankX, 0);
        var farShallowFlood = terrain.SampleFarWaterColumn(shallowX, 0);
        Check.That(farBankFlood is { } fb1 && !fb1.OceanSea && Math.Abs(fb1.WaterTop - FloodLevel) < 1e-4,
            $"FarField retains winning flood at {FloodLevel:F1} m on full-share coastal bank (top={farBankFlood?.WaterTop:F2}, oceanSea={farBankFlood?.OceanSea}, R12715-1)");
        Check.That(farShallowFlood is { } fs1 && !fs1.OceanSea && Math.Abs(fs1.WaterTop - FloodLevel) < 1e-4,
            $"FarField retains winning flood at {FloodLevel:F1} m on coastal shallow (top={farShallowFlood?.WaterTop:F2}, oceanSea={farShallowFlood?.OceanSea}, R12715-1)");

        // WaveState & PlayerWaterProbe: never drag the 3.5 m flood down to sea level 2.0 on bank OR wet coastal shallow!
        (double bankLift, _, _, float bankShare) = terrain.WaveState(bankX, FloodLevel, 0, bankFlood);
        Check.That(bankLift == 0d && bankShare == 0f,
            $"WaveState keeps full-share bank flood at staged level with share=0 (lift={bankLift:F2}, share={bankShare:F2}, R12715-1)");

        WaterSample shallowFlood = terrain.Water.Sample(shallowX, 0);
        WorldOceanSample shallowOcean = terrain.Ocean.SampleAt(shallowX, WaterRules.SeaSurface, 0);
        Check.That(shallowOcean.Active && shallowOcean.Wet && shallowOcean.Share >= 0.99f,
            $"ocean is actively wet on coastal shallow (wet={shallowOcean.Wet}, y={shallowOcean.SurfaceWorldY:F2}, share={shallowOcean.Share:F2})");
        (double shallowLift, _, _, float shallowShare) = terrain.WaveState(shallowX, FloodLevel, 0, shallowFlood);
        Check.That(shallowLift == 0d && shallowShare == 0f && Math.Abs((shallowFlood.Top + shallowLift) - FloodLevel) < 1e-6,
            $"WaveState does not replace raised {FloodLevel:F1} m flood with sea level on wet coastal shallow (lift={shallowLift:F2}, share={shallowShare:F2}, R12715-1)");

        PlayerWaterProbe probe = new(engine);
        float standingHalf = PlayerBody.Height(CharacterStance.Standing) * 0.5f;
        PlayerWorldPosition wadingBank = PlayerWorldPosition.FromWorld(bankX, bankDrawn + 0.1 + standingHalf, 0);
        Vector3 wadingBankLocal = frame.ToLocal((float)wadingBank.WorldX, (float)wadingBank.WorldY, (float)wadingBank.WorldZ);
        bool inFlood = probe.TrySwim(terrain.Session, wadingBank, wadingBankLocal,
            CharacterStance.Standing, out CharacterMovementRequest floodMove, terrain.Water, terrain.WaveState);
        bool expectedBankSwim = (FloodLevel - bankDrawn) > PlayerSwimming.WadeDepth;
        Check.That(inFlood && (floodMove.Mode == CharacterMovementMode.Swimming) == expectedBankSwim
            && Math.Abs(probe.LastCheck.Surface - FloodLevel) < 0.01 && probe.LastOceanShare == 0f,
            $"player on flooded coastal bank gets staged flood surface {FloodLevel:F1} m with oceanShare=0 and depth-appropriate mode (depth={FloodLevel - bankDrawn:F2}, inWater={inFlood}, mode={floodMove.Mode}, surface={probe.LastCheck.Surface:F2}, share={probe.LastOceanShare:F2}, R12715-1)");

        // 3. After flood recedes: coastal bank & shallow tiles retire their flood meshes and return to engine.Ocean coverage!
        floodStage.FloodLevel = null;
        terrain.RefreshWater([floodBounds]);
        SyncAllTiles();
        Check.That(terrain.WaterTileElevationRangeAt(bankX, 0) is null
            && terrain.WaterTileElevationRangeAt(shallowX, 0) is null
            && terrain.WaterFacts.Length == baselineTiles,
            $"after flood recession, WaterSurfaces clears flood mesh and returns to engine.Ocean coverage (tiles={terrain.WaterFacts.Length}, baseline={baselineTiles}, {terrain.WaterReadout()}, R12715-1)");
        var farBankAfter = terrain.SampleFarWaterColumn(bankX, 0);
        var farShallowAfter = terrain.SampleFarWaterColumn(shallowX, 0);
        Check.That(farBankAfter is { } fb2 && fb2.WaterTop <= fb2.Ground && !fb2.OceanSea,
            $"FarField returns coastal bank to dry ground after recession (top={farBankAfter?.WaterTop:F2}, R12715-1)");
        Check.That(farShallowAfter is { } fs2 && fs2.OceanSea && double.IsNegativeInfinity(fs2.WaterTop),
            $"FarField returns coastal shallow to engine.Ocean coverage after recession (oceanSea={farShallowAfter?.OceanSea}, R12715-1)");

        WaterSample shallowAfter = terrain.Water.Sample(shallowX, 0);
        (_, _, _, float shallowShareAfter) = terrain.WaveState(shallowX, shallowAfter.Top, 0, shallowAfter);
        Check.That(shallowAfter.Body == WaterBody.Sea && shallowShareAfter >= 0.99f,
            $"coastal shallow returns to full engine.Ocean wave coverage after recession (body={shallowAfter.Body}, share={shallowShareAfter:F2}, R12715-1)");

        terrain.Water.Stages = null;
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

    private sealed class CoastalFloodStage(double minX, double maxX, double minZ, double maxZ) : IWaterStage
    {
        internal double? FloodLevel { get; set; }
        public ReachStage? At(int reach) => null;
        public bool LakeIce(Lake lake) => false;
        public bool Floodable(double x, double z) => x >= minX && x <= maxX && z >= minZ && z <= maxZ;
        public (double Level, int Reach)? FloodAt(double x, double z) =>
            FloodLevel is double level && Floodable(x, z) ? (level, 1) : null;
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
