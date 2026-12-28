using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Full-product headless checks for #12436 ("Black-powder smoke and flash for Wandering's guns, and the Engine's new
/// particle effects"): flintlock pan + delayed barrel firing, percussion/scatter discharges, indoor-vs-outdoor routing
/// (open sky -> <c>engine.PowderSmoke</c>; roofed house / separate room -> <c>IndoorSmokeModule.PuffSmoke</c>),
/// <c>ReadAlong</c> sight blocking, and persistence round-trip across two fresh <see cref="CraftSurviveProduct"/> instances.
/// </summary>
internal static class PowderSmokeChecks
{
    private const ulong Seed = 97;
    private const int WorldMetres = 4096;
    private const uint StepsPerSecond = 60;
    private const string Unread = "audio/";

    internal static void Run()
    {
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files = ReadContent();
        WorldMap world = WorldMapGenerator.Generate(new TerrainConfiguration(Seed, WorldMetres));
        string folder = Directory.CreateTempSubdirectory("powder-smoke-").FullName;
        try
        {
            using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder, Content = files }))
            {
                host.Call(engine =>
                {
                    ProductSaveSlot<WorldMapSave> slot = new(engine, new ProductStore(engine), SaveManifest.WorldMap, new WorldMapCodec());
                    Check.That(slot.Save(new WorldMapSave(1, world)), "world map saved for powder-smoke test");
                });

                CraftSurviveProduct game = host.Call(real =>
                {
                    IEngineContext proxy = OriginWatchingEngineProxy.Create(real);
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

                Step(5);

                // 1. Flintlock two-stage firing outdoors: pan puff immediate, barrel delayed ~0.045 s.
                host.Call(_ =>
                {
                    game.SeenPowderSmoke.ClearCommand();
                    game.SeenCombat.SelectWeaponFromCommand(WeaponCatalog.FlintlockMusketId);
                    game.SeenCombat.SwingFromCommand();
                    Check.Equal(1, game.SeenPowderSmoke.PendingFlintlockCount, "flintlock musket schedules delayed barrel discharge");
                    Check.Equal(1L, game.SeenPowderSmoke.OutdoorShotCount, "flintlock pan puffs immediately outdoors");
                    Check.Equal(0L, game.SeenPowderSmoke.IndoorPuffCount, "open sky shot does not route to indoor smoke");
                });

                Step(4); // 4/60 s = 0.067 s > 0.045 s pan delay
                host.Call(_ =>
                {
                    Check.Equal(0, game.SeenPowderSmoke.PendingFlintlockCount, "delayed flintlock barrel fires after ~0.045 s");
                    Check.Equal(2L, game.SeenPowderSmoke.OutdoorShotCount, "flintlock emits pan + barrel shots outdoors");
                    Check.That(game.SeenPowderSmoke.ActiveOutdoorCloudCount >= 2, "flintlock shots create outdoor PowderSmoke clouds");
                });

                // 2. Percussion revolver fires crisply in one stage without pan delay; coach gun fans across 3 lobes.
                host.Call(_ =>
                {
                    long shotsBefore = game.SeenPowderSmoke.OutdoorShotCount;
                    Check.That(game.SeenPowderSmoke.FirePlayerWeapon(WeaponCatalog.PercussionRevolverId, aimingDownSights: false), "revolver fires");
                    Check.Equal(0, game.SeenPowderSmoke.PendingFlintlockCount, "revolver has no pan delay");
                    Check.Equal(shotsBefore + 1L, game.SeenPowderSmoke.OutdoorShotCount, "revolver emits one crisp outdoor plume");

                    shotsBefore = game.SeenPowderSmoke.OutdoorShotCount;
                    Check.That(game.SeenPowderSmoke.FirePlayerWeapon(WeaponCatalog.CoachGunId, aimingDownSights: false), "coach gun fires");
                    Check.Equal(0, game.SeenPowderSmoke.PendingFlintlockCount, "percussion coach gun has no pan delay");
                    Check.Equal(shotsBefore + 3L, game.SeenPowderSmoke.OutdoorShotCount, "coach gun emits 3-lobe broad scatter plume");
                });

                // 3. Indoor routing inside a roofed overworld enclosure -> IndoorSmokeModule.PuffSmoke (NOT outdoor PowderSmoke).
                host.Call(_ =>
                {
                    game.SeenPowderSmoke.ClearCommand();
                    Vector3 eyeWorld = game.SeenPlayer.WorldEyePosition;
                    long cx = (long)Math.Floor(eyeWorld.X);
                    long cy = (long)Math.Floor(eyeWorld.Y);
                    long cz = (long)Math.Floor(eyeWorld.Z);

                    // Build a small plank roof directly above the muzzle position so HasSolidRoofAbove returns true.
                    List<VoxelAddress> roof = [];
                    for (long dx = -3; dx <= 3; dx++)
                    {
                        for (long dz = -3; dz <= 3; dz++)
                        {
                            roof.Add(new VoxelAddress(cx + dx, cy + 2, cz + dz));
                        }
                    }

                    game.SeenTerrain.TryEditCells(roof, TerrainEditKind.Set, (ushort)BlockId.Planks);
                    long outdoorBefore = game.SeenPowderSmoke.OutdoorShotCount;
                    long indoorBefore = game.SeenPowderSmoke.IndoorPuffCount;

                    Check.That(game.SeenPowderSmoke.FirePlayerWeapon(WeaponCatalog.PercussionPistolId, aimingDownSights: false), "indoor pistol shot fires");
                    Check.Equal(outdoorBefore, game.SeenPowderSmoke.OutdoorShotCount, "roofed overworld shot does NOT emit outdoor PowderSmoke");
                    Check.Equal(indoorBefore + 1L, game.SeenPowderSmoke.IndoorPuffCount, "roofed overworld shot puffs into room-respecting IndoorSmokeModule");
                    Check.That(game.SeenIndoorSmoke.ActivePlaceCount >= 1, "indoor shot allocated an indoor VoxelPlace");

                    // Clear the temporary roof and verify open sky routes back to outdoor PowderSmoke.
                    game.SeenTerrain.TryEditCells(roof, TerrainEditKind.Clear, TerrainConstants.EmptyMaterial);
                    game.SeenIndoorSmoke.ClearAll();
                });

                // 4. Separate indoor space (combat-lab debug room) ALWAYS routes to IndoorSmokeModule, never outdoor PowderSmoke.
                host.Call(_ =>
                {
                    game.SeenPlayer.EnterDebugRoom(DebugRoomCatalog.CombatLab);
                    long outdoorBefore = game.SeenPowderSmoke.OutdoorShotCount;
                    long indoorBefore = game.SeenPowderSmoke.IndoorPuffCount;
                    Check.That(game.SeenPowderSmoke.FirePlayerWeapon(WeaponCatalog.RifledMusketId, aimingDownSights: false), "combat-lab musket shot fires");
                    Check.Equal(outdoorBefore, game.SeenPowderSmoke.OutdoorShotCount, "separate room shot does NOT emit outdoor PowderSmoke");
                    Check.Equal(indoorBefore + 1L, game.SeenPowderSmoke.IndoorPuffCount, "separate room shot puffs into IndoorSmokeModule");
                    game.SeenIndoorSmoke.DisposeSessionPlaces(game.SeenPlayer.ActiveDebugRoom!.Session);
                    game.SeenPlayer.ReturnFromSeparateSpace();
                });

                // 5. Mixed-cover smoke sight filter (R12436-2): a real engine.PowderSmoke plume hiding ONLY the eyes ray
                // removes an observer whose middle ray was blocked by solid cover (SightLineMask.Eyes), while an
                // unoccluded observer (SightLineMask.Both) still sees via the clear middle ray.
                host.Call(real =>
                {
                    game.SeenPowderSmoke.ClearCommand();
                    Vector3 baseLocal = game.SeenFrame.ToLocal(game.SeenPlayer.WorldFeetPosition);
                    Vector3 eyeOrigin = baseLocal + new Vector3(0f, 1.5f, 0f);
                    Vector3 targetMiddle = baseLocal + new Vector3(0f, 0.5f, 12f);
                    Vector3 targetEyes = baseLocal + new Vector3(0f, 5.5f, 12f);
                    Vector3 highPlumeAt = baseLocal + new Vector3(0f, 3.5f, 6f);
                    // Restore a billowed high plume centered on the upper (eyes) ray above open ground, leaving the
                    // lower middle ray completely clear of smoke.
                    PowderSmokeCloud highPlume = new(
                        At: highPlumeAt,
                        Hides: 45f,
                        Spread: new Vector3(1.1f, 0.7f, 1.1f),
                        Lean: Vector3.Zero,
                        Direction: Vector3.UnitZ,
                        Jet: 0f,
                        AgeSeconds: 2.0f,
                        Ground: baseLocal.Y,
                        Rise: 0f);
                    real.PowderSmoke.Restore(new PowderSmokeCloudsRequest(new PowderSmokeCloud[] { highPlume }));
                    // Fire a small open-air charge at the same high point so PowderSmokeModule marks outdoor clouds
                    // active through its normal path (EngineTestHost keeps admitted=0, so the restored plume billows).
                    game.SeenPowderSmoke.FireOverworldCharge(highPlumeAt, radiusMetres: 0.5f);

                    float seenMiddle = game.SeenPowderSmoke.VisibilityAlong(game.SeenTerrain.Session, isOverworld: true, eyeOrigin, targetMiddle);
                    float seenEyes = game.SeenPowderSmoke.VisibilityAlong(game.SeenTerrain.Session, isOverworld: true, eyeOrigin, targetEyes);
                    Check.That(!PowderSmokeRules.HidesTarget(seenMiddle), $"lower middle ray stays clear of high plume (seen={seenMiddle:F3})");
                    Check.That(PowderSmokeRules.HidesTarget(seenEyes), $"upper eyes ray is hidden by high plume (seen={seenEyes:F3})");

                    HashSet<int> seeing = [101, 102, 103];
                    (int Id, Vector3 EyeLocal, SightLineMask ClearLines)[] observers =
                    [
                        (101, eyeOrigin, SightLineMask.Eyes),   // low wall blocked middle; plume blocks eyes -> MUST be hidden
                        (102, eyeOrigin, SightLineMask.Both),   // open ground; clear middle ray -> stays visible
                        (103, eyeOrigin, SightLineMask.Middle), // overhang blocked eyes; clear middle ray -> stays visible
                    ];
                    game.SeenPowderSmoke.FilterSeeingBySmoke(
                        game.SeenTerrain.Session, isOverworld: true, observers, targetMiddle, targetEyes, seeing);
                    Check.That(!seeing.Contains(101), "observer with wall-blocked middle + smoke-hidden eyes is removed from seeing");
                    Check.That(seeing.Contains(102), "observer with both rays clear of walls sees through clear middle ray");
                    Check.That(seeing.Contains(103), "observer with clear middle ray stays visible");
                });

                // 6. Fire an outdoor volley, verify sight blocking, save via Dispose, then reload in a fresh product instance!
                int savedClouds = 0;
                host.Call(_ =>
                {
                    game.SeenPowderSmoke.ClearCommand();
                    game.SeenPowderSmoke.VolleyCommand(10, WeaponCatalog.RifledMusketId);
                    savedClouds = game.SeenPowderSmoke.ActiveOutdoorCloudCount;
                    Check.That(savedClouds >= 10, $"outdoor volley created at least 10 clouds (got {savedClouds})");
                    (bool saved, int count) = game.SeenPowderSmoke.SaveNow();
                    Check.That(saved && count == savedClouds, $"PowderSmoke.SaveNow persisted {count} clouds");
                    game.Dispose();
                });
                Check.That(savedClouds >= 10, "saved cloud count captured");
            }

            // Second fresh EngineTestHost + CraftSurviveProduct instance on the same persistence folder: must restore clouds!
            using (EngineTestHost reloadHost = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder, Content = files }))
            {
                reloadHost.Call(real =>
                {
                    IEngineContext proxy = OriginWatchingEngineProxy.Create(real);
                    ProductContent content = new(files.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray(), proxy.Content);
                    CraftSurviveProduct reloaded = new(new ProductCreateContext(proxy, content,
                        new ProductInputConfiguration(new InputBinding(1, 1, 1), new InputContext(default), default, default)));
                    reloaded.Start();
                    reloaded.BeginPlay();
                    Check.That(reloaded.SeenPowderSmoke.ActiveOutdoorCloudCount >= 10,
                        $"reloaded CraftSurviveProduct restored saved PowderSmoke clouds (got {reloaded.SeenPowderSmoke.ActiveOutdoorCloudCount})");
                    Check.That(reloaded.SeenPowderSmoke.StatusReadout().Contains("restore=restored", StringComparison.Ordinal),
                        $"status readout reports restored powder smoke ({reloaded.SeenPowderSmoke.StatusReadout()})");
                    reloaded.Dispose();
                });
            }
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

        throw new DirectoryNotFoundException("No content/game folder above test binary.");
    }

    private class OriginWatchingEngineProxy : System.Reflection.DispatchProxy
    {
        private IEngineContext real = null!;
        private ICameraViewService cameraView = null!;

        internal static IEngineContext Create(IEngineContext real)
        {
            object proxy = Create<IEngineContext, OriginWatchingEngineProxy>();
            OriginWatchingEngineProxy instance = (OriginWatchingEngineProxy)proxy;
            instance.real = real;
            instance.cameraView = OriginWatchingCameraViewProxy.Create(real.CameraView);
            return (IEngineContext)proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null) return null;
            if (targetMethod.Name is nameof(IEngineContext.CameraView) or "get_CameraView") return cameraView;
            return targetMethod.Invoke(real, args);
        }
    }
}
