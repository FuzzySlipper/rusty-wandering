using System.Numerics;
using System.Reflection;
using System.Text;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Moving the world's origin shifts living world-space particles by new local minus old local, re-anchors
/// world emitters in place, and leaves backdrop particles (distant storm clouds and home's horizon lights)
/// flagged <see cref="PresentationParticleDescriptor.Backdrop"/> so the Engine keeps them on the skyline (#12604).
/// </summary>
internal static class OriginParticles
{
    private const ulong Seed = 95;
    private const int WorldMetres = 4096;
    private const uint StepsPerSecond = 60;
    private const int WorkerThreads = 64;
    private const string Unread = "audio/";
    private const float Tolerance = 1e-3f;

    internal static void Run()
    {
        ThreadPool.SetMinThreads(WorkerThreads, WorkerThreads);
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files = ReadContent();
        WorldMap world = WorldMapGenerator.Generate(new TerrainConfiguration(Seed, WorldMetres));
        string folder = Directory.CreateTempSubdirectory("origin-particles-").FullName;
        try
        {
            using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder, Content = files });
            host.Call(engine =>
            {
                ProductSaveSlot<WorldMapSave> slot = new(engine, new ProductStore(engine), SaveManifest.WorldMap, new WorldMapCodec());
                Check.That(slot.Save(new WorldMapSave(1, world)), "the 4 km world is saved for the product");
            });

            List<Vector3> shifts = [];
            List<Vector3> powderShifts = [];
            List<PresentationParticleDescriptor> created = [];
            List<PresentationParticleDescriptor> updated = [];
            List<PresentationParticleDescriptor> emitted = [];
            CraftSurviveProduct game = host.Call(real =>
            {
                // Request flat clouds so HorizonWeather exercises its backdrop glass-storm particle body
                // deterministically on GPU workers (where volumetric clouds default on) as well as software adapters (#12604, #12379).
                real.RendererSettings.Set(real.RendererSettings.Read().Requested with
                {
                    VolumetricClouds = VolumetricCloudsQuality.Off,
                });
                IEngineContext proxy = OriginEngineProxy.Create(real, shifts, powderShifts, created, updated, emitted);
                ProductContent content = new(files.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray(), proxy.Content);
                CraftSurviveProduct made = new(new ProductCreateContext(proxy, content,
                    new ProductInputConfiguration(new InputBinding(1, 1, 1), new InputContext(default), default, default)));
                made.Start();
                made.BeginPlay();
                return made;
            });

            ulong step = 0;
            void Step(int count = 1)
            {
                for (int i = 0; i < count; i++)
                {
                    ProductUpdateFacts facts = new(ProductLifecycleState.Running, 1, 1, step * (1_000_000_000ul / StepsPerSecond), step, StepsPerSecond, 1, 0, 1d / StepsPerSecond);
                    host.Call(_ => game.Update(new ProductUpdate(facts, [])));
                    step++;
                }
            }

            // Set midnight, place home past the far-field reach so its window lights live in the backdrop,
            // and summon a distant glass storm so HorizonWeather builds its glowing backdrop cloud body.
            created.Clear();
            updated.Clear();
            host.Call(_ =>
            {
                game.SetNightAndHome(0d, new Vector2(-1900f, 0f));
                game.SummonHorizonStorm(20_000d, 0d);
            });
            int stormSteps = 0;
            for (int i = 0; i < 2400; i++)
            {
                Step(1);
                stormSteps = i + 1;
                if (created.Any(d => d.SignalId == "craftsurvive.horizon.front")
                    && created.Any(d => d.SignalId == "craftsurvive.horizon.light"))
                {
                    break;
                }
            }

            // Verify backdrop emitters (distant storm cloud body and distant home lights) all set Backdrop = true.
            PresentationParticleDescriptor[] stormBodies = [.. created.Concat(updated).Where(d => d.SignalId == "craftsurvive.horizon.front")];
            Check.That(stormBodies.Length > 0, $"distant storm front created a HorizonWeather cloud body emitter (after {stormSteps} steps)");
            Check.That(stormBodies.All(d => d.Backdrop), "every distant storm cloud body sets Backdrop = true");

            PresentationParticleDescriptor[] homeLights = [.. created.Concat(updated).Where(d => d.SignalId == "craftsurvive.horizon.light")];
            Check.That(homeLights.Length > 0, "distant home at night created HorizonLandmarks window light emitters");
            Check.That(homeLights.All(d => d.Backdrop), "distant home window lights past far-field reach set Backdrop = true");

            // Real origin move #1: jump +X past the 1,024 m RebaseThreshold.
            WorldFrame frame = host.Call(_ => game.SeenFrame);
            (long X, long Y, long Z) origin0 = frame.Origin;
            Vector3 probeWorld = new(1150f, 80f, 25f);
            Vector3 probeLocalBefore1 = frame.ToLocal(probeWorld);
            shifts.Clear();
            powderShifts.Clear();

            double targetX1 = origin0.X + PlayerConstants.RebaseThreshold + 128d;
            Check.That(host.Call(_ => game.TeleportTo(targetX1, origin0.Z)), "player teleports past +1024 m rebase threshold");
            Step(1);

            (long X, long Y, long Z) origin1 = frame.Origin;
            Vector3 probeLocalAfter1 = frame.ToLocal(probeWorld);
            Vector3 expectedOffset1 = probeLocalAfter1 - probeLocalBefore1;
            Check.That(origin1 != origin0, $"first origin move committed a rebase ({origin0} -> {origin1})");
            Check.Equal(1, shifts.Count, "first origin move calls Presentation.ShiftParticles exactly once");
            Check.Equal(1, powderShifts.Count, "first origin move calls PowderSmoke.Shift exactly once (#12436)");
            Check.That(Vector3.Distance(expectedOffset1, shifts[0]) < Tolerance,
                $"first ShiftParticles offset matches newLocal - oldLocal (expected {expectedOffset1}, got {shifts[0]})");
            Check.That(Vector3.Distance(expectedOffset1, powderShifts[0]) < Tolerance,
                $"first PowderSmoke.Shift offset matches newLocal - oldLocal (expected {expectedOffset1}, got {powderShifts[0]})");
            Check.That(shifts[0].X < -PlayerConstants.RebaseThreshold + 1f,
                $"moving origin in +X produces a negative X ShiftParticles offset ({shifts[0]})");

            // Place a lit lamp right beside the player so LampLights creates world-space fire emitters
            // (flame, embers, smoke).
            long lampX = (long)Math.Floor(targetX1) + 3;
            long lampZ = origin0.Z;
            long lampY = (long)Math.Floor(host.Call(_ => game.GroundAt(lampX, lampZ)));
            Vector3 lampFireWorld = new(lampX + 0.5f, lampY + 1.1f, lampZ + 0.5f);
            created.Clear();
            updated.Clear();
            host.Call(_ => game.PlaceLitLamp(lampX, lampY, lampZ));
            Step(2);

            PresentationParticleDescriptor[] lampCreated = [.. created.Where(d => d.SignalId.StartsWith("craftsurvive.lamp.0.", StringComparison.Ordinal))];
            Check.Equal(Fires.EmittersPerFire, lampCreated.Length, "lit lamp creates flame, embers and smoke emitters");
            Check.That(lampCreated.All(d => !d.Backdrop), "lamp fire emitters (flame, embers, smoke) are world-space (Backdrop = false)");
            Vector3 lampAnchorBefore = lampCreated[0].Anchor.Position;
            Check.That(Vector3.Distance(frame.ToLocal(lampFireWorld), lampAnchorBefore) < Tolerance,
                $"lamp fire emitter starts at local world position ({lampAnchorBefore} vs {frame.ToLocal(lampFireWorld)})");

            // Verify one-shot world bursts (dust, splinters, sparks, splash, flash) leave Backdrop = false.
            foreach (Cue cue in Bursts.BurstCues)
            {
                foreach (PresentationParticleDescriptor burst in Bursts.DescribeCue(cue, Vector3.Zero, 1UL))
                {
                    Check.That(!burst.Backdrop, $"world burst '{burst.SignalId}' keeps Backdrop = false");
                }
            }

            // Real origin move #2: jump -X past the 1,024 m RebaseThreshold in the opposite direction.
            Vector3 probeLocalBefore2 = frame.ToLocal(probeWorld);
            shifts.Clear();
            powderShifts.Clear();
            created.Clear();
            updated.Clear();

            double targetX2 = origin1.X - PlayerConstants.RebaseThreshold - 128d;
            Check.That(host.Call(_ => game.TeleportTo(targetX2, origin1.Z)), "player teleports past -1024 m rebase threshold");
            Step(1);

            (long X, long Y, long Z) origin2 = frame.Origin;
            Vector3 probeLocalAfter2 = frame.ToLocal(probeWorld);
            Vector3 expectedOffset2 = probeLocalAfter2 - probeLocalBefore2;
            Check.That(origin2 != origin1, $"second origin move committed a rebase ({origin1} -> {origin2})");
            Check.Equal(1, shifts.Count, "second origin move calls Presentation.ShiftParticles exactly once");
            Check.Equal(1, powderShifts.Count, "second origin move calls PowderSmoke.Shift exactly once (#12436)");
            Check.That(Vector3.Distance(expectedOffset2, shifts[0]) < Tolerance,
                $"second ShiftParticles offset matches newLocal - oldLocal (expected {expectedOffset2}, got {shifts[0]})");
            Check.That(Vector3.Distance(expectedOffset2, powderShifts[0]) < Tolerance,
                $"second PowderSmoke.Shift offset matches newLocal - oldLocal (expected {expectedOffset2}, got {powderShifts[0]})");
            Check.That(shifts[0].X > PlayerConstants.RebaseThreshold - 1f,
                $"moving origin in -X produces a positive X ShiftParticles offset ({shifts[0]})");

            // Lamp fire emitters are re-anchored in place via UpdateEmitter (not recreated) to oldAnchor + shiftOffset.
            Check.That(!created.Any(d => d.SignalId.StartsWith("craftsurvive.lamp.0.", StringComparison.Ordinal)),
                "rebasing does not dispose and recreate lamp fire emitters");
            PresentationParticleDescriptor[] lampUpdated = [.. updated.Where(d => d.SignalId.StartsWith("craftsurvive.lamp.0.", StringComparison.Ordinal))];
            Check.Equal(Fires.EmittersPerFire, lampUpdated.Length, "rebasing updates all three lamp fire emitters in place");
            Vector3 expectedLampAnchor = lampAnchorBefore + shifts[0];
            Check.That(lampUpdated.All(d => !d.Backdrop && Vector3.Distance(d.Anchor.Position, expectedLampAnchor) < Tolerance),
                $"re-anchored lamp fire emitters land at oldAnchor + shiftOffset ({expectedLampAnchor})");

            // Backdrop emitters (storm cloud bodies and distant home lights) stay in backdrop space without shifting on rebase.
            Check.That(!created.Concat(updated).Any(d => d.SignalId == "craftsurvive.horizon.front" && !d.Backdrop),
                "distant storm cloud bodies remain in backdrop space across a rebase");
            Check.That(!created.Concat(updated).Any(d => d.SignalId == "craftsurvive.horizon.light" && !d.Backdrop),
                "distant home lights remain in backdrop space across a rebase");

            host.Call(_ => game.Dispose());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static IReadOnlyDictionary<string, ReadOnlyMemory<byte>> ReadContent()
    {
        for (DirectoryInfo? at = new(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            string root = Path.Combine(at.FullName, "content", "game");
            if (!Directory.Exists(root)) continue;
            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(path => (Path: path, Name: Path.GetRelativePath(root, path).Replace('\\', '/')))
                .Where(file => !file.Name.StartsWith(Unread, StringComparison.Ordinal))
                .ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file.Path));
        }

        throw new DirectoryNotFoundException("The lane runs from inside the repository: no content/game above it.");
    }
}

/// <summary>
/// Forwards every Engine service to the real <see cref="EngineTestHost"/> while spying on
/// <see cref="IPresentationService"/> particle calls and reporting <c>Watching = true</c> so
/// <see cref="CraftSurviveProduct.Update"/> advances live gameplay headlessly.
/// </summary>
internal class OriginEngineProxy : DispatchProxy
{
    private IEngineContext real = null!;
    private IPresentationService presentation = null!;
    private IPowderSmokeService powderSmoke = null!;
    private ICameraViewService cameraView = null!;
    private IRendererSettingsService rendererSettings = null!;

    internal static IEngineContext Create(IEngineContext real, List<Vector3> shifts, List<Vector3> powderShifts, List<PresentationParticleDescriptor> created,
        List<PresentationParticleDescriptor> updated, List<PresentationParticleDescriptor> emitted)
    {
        object proxy = Create<IEngineContext, OriginEngineProxy>();
        OriginEngineProxy instance = (OriginEngineProxy)proxy;
        instance.real = real;
        instance.presentation = OriginPresentationProxy.Create(real.Presentation, shifts, created, updated, emitted);
        instance.powderSmoke = OriginPowderSmokeProxy.Create(real.PowderSmoke, powderShifts);
        instance.cameraView = OriginWatchingCameraViewProxy.Create(real.CameraView);
        instance.rendererSettings = CloudSpyRendererSettingsProxy.Create(real.RendererSettings, () => VolumetricCloudsQuality.Off);
        return (IEngineContext)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        if (targetMethod.Name is nameof(IEngineContext.Presentation) or "get_Presentation") return presentation;
        if (targetMethod.Name is nameof(IEngineContext.PowderSmoke) or "get_PowderSmoke") return powderSmoke;
        if (targetMethod.Name is nameof(IEngineContext.CameraView) or "get_CameraView") return cameraView;
        if (targetMethod.Name is nameof(IEngineContext.RendererSettings) or "get_RendererSettings") return rendererSettings;
        return targetMethod.Invoke(real, args);
    }
}

internal class OriginPowderSmokeProxy : DispatchProxy
{
    private IPowderSmokeService real = null!;
    private List<Vector3> shifts = null!;

    internal static IPowderSmokeService Create(IPowderSmokeService real, List<Vector3> shifts)
    {
        object proxy = Create<IPowderSmokeService, OriginPowderSmokeProxy>();
        OriginPowderSmokeProxy instance = (OriginPowderSmokeProxy)proxy;
        instance.real = real;
        instance.shifts = shifts;
        return (IPowderSmokeService)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        if (targetMethod.Name == nameof(IPowderSmokeService.Shift) && args is [Vector3 offset])
        {
            shifts.Add(offset);
        }

        return targetMethod.Invoke(real, args);
    }
}

internal class OriginPresentationProxy : DispatchProxy
{
    private IPresentationService real = null!;
    private List<Vector3> shifts = null!;
    private List<PresentationParticleDescriptor> created = null!;
    private List<PresentationParticleDescriptor> updated = null!;
    private List<PresentationParticleDescriptor> emitted = null!;

    internal static IPresentationService Create(IPresentationService real, List<Vector3> shifts, List<PresentationParticleDescriptor> created,
        List<PresentationParticleDescriptor> updated, List<PresentationParticleDescriptor> emitted)
    {
        object proxy = Create<IPresentationService, OriginPresentationProxy>();
        OriginPresentationProxy instance = (OriginPresentationProxy)proxy;
        instance.real = real;
        instance.shifts = shifts;
        instance.created = created;
        instance.updated = updated;
        instance.emitted = emitted;
        return (IPresentationService)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        switch (targetMethod.Name)
        {
            case nameof(IPresentationService.ShiftParticles) when args is [Vector3 offset]:
                shifts.Add(offset);
                break;
            case nameof(IPresentationService.CreateEmitter) when args is [PresentationParticleDescriptor descriptor]:
                created.Add(descriptor);
                break;
            case nameof(IPresentationService.UpdateEmitter) when args is [_, PresentationParticleDescriptor descriptor]:
                updated.Add(descriptor);
                break;
            case nameof(IPresentationService.EmitParticles) when args is [PresentationParticleDescriptor descriptor]:
                emitted.Add(descriptor);
                break;
        }

        return targetMethod.Invoke(real, args);
    }
}

internal class OriginWatchingCameraViewProxy : DispatchProxy
{
    private ICameraViewService real = null!;

    internal static ICameraViewService Create(ICameraViewService real)
    {
        object proxy = Create<ICameraViewService, OriginWatchingCameraViewProxy>();
        ((OriginWatchingCameraViewProxy)proxy).real = real;
        return (ICameraViewService)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        if (targetMethod.Name == nameof(ICameraViewService.ReadSurface))
        {
            CameraSurfaceReadout surface = real.ReadSurface();
            return surface with { Reported = true, Watching = true };
        }

        return targetMethod.Invoke(real, args);
    }
}
