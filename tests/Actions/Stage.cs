using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using Rusty.Engine.Testing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Shared headless world and Engine host for the Actions baseline recordings (#12725). Built once per
/// lane run so individual action, combat, menu, hotbar and pack-use sessions start quickly and run
/// deterministically without a window.
/// </summary>
internal sealed class Stage : IDisposable
{
    private const int WorldMetres = 256;
    private const int WorkerThreads = 64;

    /// <summary>Content never needed by headless controls, combat or pack runs, skipped so the lane starts fast.</summary>
    private static readonly string[] Unread = ["audio/", "people/parahuman/"];

    private readonly string folder = Directory.CreateTempSubdirectory("actions-lane-").FullName;
    private readonly EngineTestHost host;
    private readonly UiSpy uiSpy;

    private static readonly Lazy<Dictionary<string, ReadOnlyMemory<byte>>> CachedContentFiles = new(() => ReadContentFiles(includePeopleMeshes: false));
    private static readonly Lazy<Dictionary<string, ReadOnlyMemory<byte>>> CachedFullContentFiles = new(() => ReadContentFiles(includePeopleMeshes: true));

    internal Stage()
    {
        ThreadPool.SetMinThreads(WorkerThreads, WorkerThreads);
        Dictionary<string, ReadOnlyMemory<byte>> files = LoadContentFiles();

        host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder, Content = files });
        Content = new ProductContent(files.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray());
        uiSpy = new UiSpy(host.Engine);
        (Store, Ui, Terrain) = host.Call(engine =>
        {
            ProductStore store = new(engine) { DiagnosticSavesSuppressed = true };
            ProductUiPublisher ui = new(uiSpy);
            ui.OpenStream();
            return (store, ui, new TerrainWorld(engine, Content, new TerrainConfiguration(TerrainConstants.DefaultSeed, WorldMetres), Frame, store, ui));
        });
        host.Call(_ => Terrain.Start());
    }

    internal ProductContent Content { get; }

    internal WorldFrame Frame { get; } = new();

    internal ProductStore Store { get; }

    internal ProductUiPublisher Ui { get; }

    internal TerrainWorld Terrain { get; }

    /// <summary>The latest <see cref="UiValue"/> published through <see cref="ProductUiPublisher"/>.</summary>
    internal UiValue? LatestProjection => uiSpy.Latest;

    internal void Call(Action<IEngineContext> call) => host.Call(call);

    internal T Call<T>(Func<IEngineContext, T> call) => host.Call(call);

    /// <summary>
    /// Compact enclosed room with a flat stone floor at y = 2 and a tall climbable stone wall across z = 14
    /// (inner face at z = 15.0) directly in front of the player looking toward -Z (yaw = 0).
    /// </summary>
    internal static DebugRoomSpec ClimbHall { get; } = new(
        "climb-hall",
        "Climb Hall",
        "Deterministic climbable stone wall for #9143 grace-window baseline recordings.",
        VoxelSurfaceMode.GreedyCubes,
        AllowEditing: false,
        () =>
        {
            DebugRoomBuilder room = new(32, 16, 32);
            room.AddEnclosedChamber(0, 0, 31, 31, BlockId.Stone, BlockId.Stone, 10);
            room.FillBox(6, 2, 14, 25, 10, 14, BlockId.Stone);
            return room.Build(spawnFeet: new Vector3(16f, 2f, 16.5f));
        });

    public void Dispose()
    {
        host.Call(_ =>
        {
            Ui.Dispose();
            Store.Dispose();
        });
        host.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    internal static string ContentRoot()
    {
        for (DirectoryInfo? at = new(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            string content = Path.Combine(at.FullName, "content", "game");
            if (Directory.Exists(content)) return content;
        }

        throw new DirectoryNotFoundException("The lane runs from inside the repository: no content/game above it.");
    }

    internal static Dictionary<string, ReadOnlyMemory<byte>> LoadContentFiles(bool includePeopleMeshes = false) =>
        new((includePeopleMeshes ? CachedFullContentFiles : CachedContentFiles).Value, StringComparer.Ordinal);

    private static Dictionary<string, ReadOnlyMemory<byte>> ReadContentFiles(bool includePeopleMeshes)
    {
        string root = ContentRoot();
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => (Path: path, Name: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Where(file => !Unread.Any(skipped => file.Name.StartsWith(skipped, StringComparison.Ordinal))
                && (includePeopleMeshes
                    || !(file.Name.StartsWith("people/fitted/", StringComparison.Ordinal)
                        && !file.Name.EndsWith(".json", StringComparison.Ordinal))))
            .ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file.Path));
    }
}

/// <summary>
/// Runs the real <see cref="CraftSurviveProduct"/> headlessly over an isolated 256 m world so
/// recordings exercise exact production update routing (observer-camera handoff #11667, Command
/// Radial button handling #11783, pause gating) without duplicating product branching logic.
/// </summary>
internal sealed class ProductHarness : IDisposable
{
    private const int WorldMetres = 256;
    private const int StepsPerSecond = 60;
    private const double FixedDeltaSeconds = 1d / StepsPerSecond;

    private static readonly ConcurrentDictionary<int, WorldMap> CachedDefaultMaps = new();

    private readonly string folder;
    private readonly bool ownsFolder;
    private readonly EngineTestHost host;
    private readonly UiSpy uiSpy;
    private readonly IEngineContext proxyEngine;

    internal static WorldMap CachedDefaultMap(int worldMetres = WorldMetres) =>
        CachedDefaultMaps.GetOrAdd(worldMetres, static size =>
            WorldMapGenerator.Generate(new TerrainConfiguration(TerrainConstants.DefaultSeed, size)));

    internal ProductHarness(string? persistenceFolder = null, bool enterClimbHall = true, int worldMetres = WorldMetres, WorldMap? prebuiltMap = null, bool includePeopleMeshes = false)
    {
        ownsFolder = persistenceFolder is null;
        folder = persistenceFolder ?? Directory.CreateTempSubdirectory("actions-product-").FullName;
        Dictionary<string, ReadOnlyMemory<byte>> files = Stage.LoadContentFiles(includePeopleMeshes);
        host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder, Content = files });
        ProductContent content = new(
            files.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray(),
            host.Engine.Content);
        uiSpy = new UiSpy(host.Engine);
        proxyEngine = ProductEngineProxy.Create(host.Engine, uiSpy);

        // Pre-seed a tiny non-continental world if absent so CraftSurviveProduct starts synchronously and fast.
        host.Call(engine =>
        {
            using ProductStore seedStore = new(engine);
            ProductSaveSlot<WorldMapSave> worldSlot = new(engine, seedStore, SaveManifest.WorldMap, new WorldMapCodec());
            if (worldSlot.Restore().Outcome != SaveRestoreOutcome.Restored)
            {
                WorldMap map = prebuiltMap ?? CachedDefaultMap(worldMetres);
                worldSlot.Save(new WorldMapSave(1, map));
            }
        });

        Product = host.Call(_ =>
        {
            ProductInputConfiguration inputConfig = new(
                default,
                default,
                ReadOnlyMemory<ProductInputDescriptor>.Empty,
                ReadOnlyMemory<ProductInputMapping>.Empty,
                default);
            CraftSurviveProduct made = new(new ProductCreateContext(
                proxyEngine, content, inputConfig, new DebugExecutionContext(), new PreparationJobs()));
            made.Start();
            return made;
        });

        // Restored continental worlds prepare drainage & arrival off-thread (#9551); pump updates until built.
        if (!Product.ProbeWorldBuilt)
        {
            const int ContinentalPrepareTimeoutSeconds = 240;
            System.Diagnostics.Stopwatch deadline = System.Diagnostics.Stopwatch.StartNew();
            while (!Product.ProbeWorldBuilt && deadline.Elapsed < TimeSpan.FromSeconds(ContinentalPrepareTimeoutSeconds))
            {
                Update();
                Thread.Sleep(50);
            }
            if (!Product.ProbeWorldBuilt)
                throw new TimeoutException($"Timed out after {deadline.Elapsed.TotalSeconds:F1} s waiting for continental world preparation in ProductHarness.");
        }

        host.Call(_ =>
        {
            if (!includePeopleMeshes)
                Product.ProbeDisablePeoplePresence();
            Product.ProbeEnterPlay();
            if (enterClimbHall)
                Product.ProbePlayer.EnterDebugRoom(Stage.ClimbHall);
            Product.ProbePlayer.LookTo(0d, 0d);
        });
    }

    internal CraftSurviveProduct Product { get; }

    internal long Step { get; private set; }

    internal void Call(Action<CraftSurviveProduct> action) => host.Call(_ => action(Product));

    internal T Call<T>(Func<CraftSurviveProduct, T> action) => host.Call(_ => action(Product));

    internal void Update(params ProductInputEvent[] events) => host.Call(_ => UpdateInCall(events));

    internal void UpdateInCall(params ProductInputEvent[] events)
    {
        uint admitted = (Product.ProbePaused && !Product.ProbeActions.PlayTime.Goes) ? 0U : 1U;
        ProductUpdate update = new(new ProductUpdateFacts(
            ProductLifecycleState.Running,
            1,
            1,
            0,
            (ulong)Step,
            StepsPerSecond,
            admitted,
            0,
            FixedDeltaSeconds), events);
        Product.Update(update);
        Step++;
    }

    internal void UpdateWithHostTime(double hostElapsedSeconds, uint admittedSteps, params ProductInputEvent[] events)
    {
        host.Call(_ =>
        {
            ProductUpdate update = new(new ProductUpdateFacts(
                ProductLifecycleState.Running,
                1,
                1,
                0,
                (ulong)Step,
                StepsPerSecond,
                admittedSteps,
                0,
                FixedDeltaSeconds,
                false,
                1d,
                0,
                hostElapsedSeconds), events);
            Product.Update(update);
            Step += admittedSteps;
        });
    }

    internal string LatestProjectionJson() =>
        uiSpy.Latest is UiValue value ? UiValueJson.Encode(value) : "{}";

    public void Dispose()
    {
        host.Call(_ => Product.Dispose());
        host.Dispose();
        if (ownsFolder)
            Directory.Delete(folder, recursive: true);
    }
}

/// <summary>
/// Dynamic proxy around <see cref="IEngineContext"/> that forwards every service to the real
/// <see cref="EngineTestHost.Engine"/> while substituting <see cref="UiSpy"/> and reporting
/// <c>Watching = true</c> from <see cref="ICameraViewService.ReadSurface"/> so
/// <see cref="CraftSurviveProduct.Update"/> runs live gameplay updates headlessly.
/// </summary>
internal class ProductEngineProxy : DispatchProxy
{
    private IEngineContext real = null!;
    private IUiService ui = null!;
    private ICameraViewService cameraView = null!;

    internal static IEngineContext Create(IEngineContext real, IUiService ui)
    {
        object proxy = Create<IEngineContext, ProductEngineProxy>();
        ProductEngineProxy instance = (ProductEngineProxy)proxy;
        instance.real = real;
        instance.ui = ui;
        instance.cameraView = WatchingCameraViewProxy.Create(real.CameraView);
        return (IEngineContext)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        if (targetMethod.Name == nameof(IEngineContext.Ui) || targetMethod.Name == "get_Ui") return ui;
        if (targetMethod.Name == nameof(IEngineContext.CameraView) || targetMethod.Name == "get_CameraView") return cameraView;
        return targetMethod.Invoke(real, args);
    }
}

internal class WatchingCameraViewProxy : DispatchProxy
{
    private ICameraViewService real = null!;

    internal static ICameraViewService Create(ICameraViewService real)
    {
        object proxy = Create<ICameraViewService, WatchingCameraViewProxy>();
        ((WatchingCameraViewProxy)proxy).real = real;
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

/// <summary>
/// One isolated session of the game's real player, combat, inventory, survival and action modules
/// running over a shared <see cref="Stage"/>.
/// </summary>
internal sealed class ActionSession : IDisposable
{
    internal const int StepsPerSecond = 60;
    internal const double FixedDeltaSeconds = 1d / StepsPerSecond;

    private readonly Stage stage;
    private readonly GameActors actors;
    private readonly DayNightSky sky;
    private readonly BlockEntityIndex entities = new();

    internal ActionSession(Stage stage)
    {
        this.stage = stage;
        Cues = new Cues();
        stage.Ui.ResetWorld();
        (Player, Conditions, Discovery, Survival, Holdings, Inventory, Blast, Build, Dungeons, Actions, actors, Creatures, Combat, sky) = stage.Call(engine =>
        {
            PlayerController player = new(engine, stage.Terrain, stage.Frame, stage.Store, stage.Ui, Cues);
            player.Start();
            DayNightSky daySky = new(engine, () => stage.Frame.ToLocal(player.WorldEyePosition));
            WorldConditionsModule conditions = new(engine, stage.Store, stage.Terrain.SaveIdentity, daySky, () => player.HeadSubmerged, stage.Ui);
            DiscoveryModule discovery = new(engine, stage.Terrain, player, stage.Store, stage.Ui);
            WalkingCreatureSpace walking = new(stage.Terrain, stage.Frame, () => !player.InSeparateSpace);
            GameActors gameActors = new(engine, stage.Store, stage.Terrain.SaveIdentity, player, walking, () => conditions.Time);
            CreatureModule creatures = new(engine, gameActors, stage.Terrain, player, walking, () => conditions.IsNight, Cues);
            Holdings holdings = new(engine, stage.Store, stage.Terrain.SaveIdentity);
            SurvivalModule survival = new(holdings, player, conditions, stage.Ui,
                () => double.PositiveInfinity, () => WeatherExposure.None, () => "clear",
                gameActors, engine, stage.Store, stage.Terrain.SaveIdentity);
            InventoryModule inventory = new(holdings, stage.Terrain.SaveIdentity.Seed, player, discovery, survival, stage.Ui, Cues);
            BlastModule blast = new(stage.Terrain, stage.Frame, entities, Cues);
            BuildModule build = new(stage.Terrain, entities, player.Occupies);
            DungeonModule dungeons = new(engine, stage.Terrain, player, conditions, daySky, stage.Ui);
            CombatModule combat = new(engine, stage.Content, player, creatures,
                new PlayerStrike(player, stage.Terrain.Recipe.Contract.Seed, gameActors, creatures), stage.Frame, Cues);
            PlayerActionModule actions = new(player, blast, build, inventory, survival, conditions, dungeons, stage.Ui, Cues, stage.Frame, combat);
            player.InteractButtonHandler = combat.TryPressFocusedButton;

            inventory.EquipmentChanged += totals =>
            {
                player.EquippedArmour = totals.Armour;
                player.EquippedGuardBonus = totals.GuardBonus;
                survival.GearWarmth = totals.Warmth;
                survival.GearWaterproof = totals.Waterproof;
                combat.SyncEquippedWeapon(totals.MainHandWeaponId);
                combat.SyncOffHandItem(inventory.Equipped().Where(e => e.Slot == EquipmentSlot.OffHand).Select(e => e.Item.Id).FirstOrDefault());
            };
            player.DebugRoomChanged += combat.OnDebugRoomEntered;

            conditions.Start();
            discovery.Start();
            gameActors.Start();
            creatures.Start();
            survival.Start();
            inventory.Start();
            combat.Start();
            dungeons.Start();
            return (player, conditions, discovery, survival, holdings, inventory, blast, build, dungeons, actions, gameActors, creatures, combat, daySky);
        });
    }

    internal Cues Cues { get; }
    internal PlayerController Player { get; }
    internal WorldConditionsModule Conditions { get; }
    internal DiscoveryModule Discovery { get; }
    internal SurvivalModule Survival { get; }
    internal Holdings Holdings { get; }
    internal InventoryModule Inventory { get; }
    internal BlastModule Blast { get; }
    internal BuildModule Build { get; }
    internal DungeonModule Dungeons { get; }
    internal PlayerActionModule Actions { get; }
    internal CreatureModule Creatures { get; }
    internal CombatModule Combat { get; }
    internal long Step { get; private set; }

    internal ProductUpdate MakeUpdate(ReadOnlySpan<ProductInputEvent> events, uint admittedSteps = 1) =>
        new(new ProductUpdateFacts(
            ProductLifecycleState.Running,
            1,
            1,
            0,
            (ulong)Step,
            StepsPerSecond,
            admittedSteps,
            0,
            FixedDeltaSeconds), events);

    /// <summary>Advances one normal gameplay update in the product's own module order: Player -> Actions -> Combat.</summary>
    internal void StepPlay(params ProductInputEvent[] events)
    {
        stage.Call(_ =>
        {
            ProductUpdate update = MakeUpdate(events);
            Player.Update(update);
            Actions.Update(update);
            Step++;
            Combat.Update(new ProductStep(Step, 1, FixedDeltaSeconds));
        });
    }

    /// <summary>Applies paused Player Menu actions without advancing simulation time or player physics (#11784).</summary>
    internal void StepPausedMenu(params ProductInputEvent[] events)
    {
        stage.Call(_ =>
        {
            ProductUpdate update = MakeUpdate(events, admittedSteps: 0);
            Player.ClearInput();
            Actions.UpdateOptions(update);
            Actions.UpdatePausedMenu(update);
        });
    }

    /// <summary>Waits until the open-world ground around the player's spawn is resident so aiming hits terrain deterministically.</summary>
    internal void WaitForSpawnGround()
    {
        Work.Wait ready = Work.Until(() => stage.Call(_ =>
        {
            Player.HoldResidency();
            Player.LookTo(0d, -0.75d);
            ProductUpdate settle = MakeUpdate([]);
            Player.Update(settle);
            return Player.Aim().Outcome == TerrainPickOutcome.Picked;
        }), TimeSpan.FromMinutes(1), TimeSpan.FromMilliseconds(5));
        Check.That(ready.Done, $"spawn ground became resident for deterministic terrain aim: {ready}");
        Step = 0;
    }

    internal string LatestProjectionJson() =>
        stage.LatestProjection is UiValue value ? UiValueJson.Encode(value) : "{}";

    public void Dispose() => stage.Call(_ =>
    {
        Combat.Dispose();
        Actions.Dispose();
        Creatures.Dispose();
        actors.Dispose();
        Dungeons.Dispose();
        Build.Dispose();
        Blast.Dispose();
        Inventory.Dispose();
        Survival.Dispose();
        Discovery.Dispose();
        Conditions.Dispose();
        sky.Dispose();
        Player.ReturnFromSeparateSpace();
        Player.Dispose();
    });
}

/// <summary>Helpers constructing Engine <see cref="ProductInputEvent"/> values cleanly for deterministic action recordings.</summary>
internal static class InputEvents
{
    private static readonly byte[] ActionContractUtf8 = Encoding.UTF8.GetBytes(PlayerAction.Contract);
    private static readonly byte[] WorldActionContractUtf8 = Encoding.UTF8.GetBytes("craftsurvive.world.action.v1");

    internal static ProductInputEvent Key(KeyboardControl key, InputEdge edge) => new(
        InputEventKind.Key, edge, InputDevice.Keyboard, InputChannel.Key,
        InputAxis.None, key, default, default, default,
        InputClearReason.None, InputValueKind.Digital, PhaseFor(edge), InputProvenance.Physical,
        default, default, default, 0f, 0f, default, default, default, default, default);

    internal static ProductInputEvent PointerButton(PointerButton button, InputEdge edge) => new(
        InputEventKind.PointerButton, edge, InputDevice.Pointer, InputChannel.Button,
        InputAxis.None, KeyboardControl.None, button, default, default,
        InputClearReason.None, InputValueKind.Digital, PhaseFor(edge), InputProvenance.Physical,
        default, default, default, 0f, 0f, default, default, default, default, default);

    internal static ProductInputEvent PointerDelta(float dx, float dy) => new(
        InputEventKind.PointerDelta, InputEdge.None, InputDevice.Pointer, InputChannel.Axis,
        InputAxis.None, KeyboardControl.None, default, default, default,
        InputClearReason.None, InputValueKind.Axis, InputPhase.Axis, InputProvenance.Physical,
        default, default, default, dx, dy, default, default, default, default, default);

    internal static ProductInputEvent Wheel(float dy) => new(
        InputEventKind.Wheel, InputEdge.None, InputDevice.Pointer, InputChannel.Axis,
        InputAxis.None, KeyboardControl.None, default, default, default,
        InputClearReason.None, InputValueKind.Axis, InputPhase.Axis, InputProvenance.Physical,
        default, default, default, 0f, dy, default, default, default, default, default);

    internal static ProductInputEvent ControllerButton(ControllerButton button, InputEdge edge) => new(
        InputEventKind.ControllerButton, edge, InputDevice.Controller, InputChannel.Button,
        InputAxis.None, KeyboardControl.None, default, button, default,
        InputClearReason.None, InputValueKind.Digital, PhaseFor(edge), InputProvenance.Physical,
        default, default, default, 0f, 0f, default, default, default, default, default);

    internal static ProductInputEvent ControllerAxis(ControllerAxis axis, float value) => new(
        InputEventKind.ControllerAxis, InputEdge.None, InputDevice.Controller, InputChannel.Axis,
        InputAxis.None, KeyboardControl.None, default, default, axis,
        InputClearReason.None, InputValueKind.Axis, InputPhase.Axis, InputProvenance.Physical,
        default, default, default, value, 0f, default, default, default, default, default);

    internal static ProductInputEvent Clear(InputClearReason reason = InputClearReason.FocusLoss) => new(
        InputEventKind.Clear, InputEdge.None, InputDevice.Runtime, InputChannel.Clear,
        InputAxis.None, KeyboardControl.None, default, default, default,
        reason, InputValueKind.None, InputPhase.None, InputProvenance.Physical,
        default, default, default, 0f, 0f, default, default, default, default, default);

    internal static ProductInputEvent UiAction(string jsonPayload) => default(ProductInputEvent) with
    {
        Device = InputDevice.Runtime,
        ValueKind = InputValueKind.ProductPayload,
        Provenance = InputProvenance.Physical,
        PayloadContract = ActionContractUtf8,
        PayloadData = Encoding.UTF8.GetBytes(jsonPayload),
    };

    internal static ProductInputEvent WorldAction(string jsonPayload) => default(ProductInputEvent) with
    {
        Device = InputDevice.Runtime,
        ValueKind = InputValueKind.ProductPayload,
        Provenance = InputProvenance.Physical,
        PayloadContract = WorldActionContractUtf8,
        PayloadData = Encoding.UTF8.GetBytes(jsonPayload),
    };

    private static InputPhase PhaseFor(InputEdge edge) => edge switch
    {
        InputEdge.Pressed => InputPhase.Pressed,
        InputEdge.Held => InputPhase.Held,
        InputEdge.Released => InputPhase.Released,
        _ => InputPhase.None,
    };
}

/// <summary>Wraps <see cref="IEngineContext.Ui"/> to record the latest published <see cref="UiValue"/> projection without modifying product code.</summary>
internal sealed class UiSpy(IEngineContext real) : EngineFake, IEngineContext, IUiService
{
    internal UiValue? Latest { get; private set; }

    IUiService IEngineContext.Ui => this;

    UiStream IUiService.OpenStream(UiStreamRequest request) => real.Ui.OpenStream(request);

    void IUiService.PublishProjection(UiProjection projection)
    {
        Latest = projection.Value;
        real.Ui.PublishProjection(projection);
    }
}

/// <summary>Decodes an Engine <see cref="UiValue"/> into canonical JSON so tests can inspect structured projection fields directly.</summary>
internal static class UiValueJson
{
    internal static string Encode(UiValue value)
    {
        using MemoryStream ms = new();
        using Utf8JsonWriter writer = new(ms);
        WriteNode(writer, value.Nodes.Span, value.Edges.Span, value.Utf8.Span, value.Root);
        writer.Flush();
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    internal static string FormatNum(double value) => (Math.Round(value, 3) + 0d).ToString("F3", CultureInfo.InvariantCulture);

    private static void WriteNode(
        Utf8JsonWriter writer,
        ReadOnlySpan<StructuredValueNode> nodes,
        ReadOnlySpan<uint> edges,
        ReadOnlySpan<byte> utf8,
        uint index)
    {
        StructuredValueNode node = nodes[checked((int)index)];
        switch (node.Kind)
        {
            case StructuredValueKind.Null:
                writer.WriteNullValue();
                break;
            case StructuredValueKind.Bool:
                writer.WriteBooleanValue(node.BoolValue != 0);
                break;
            case StructuredValueKind.Number:
                writer.WriteNumberValue(node.NumberValue);
                break;
            case StructuredValueKind.String:
                writer.WriteStringValue(Encoding.UTF8.GetString(utf8.Slice((int)node.TextOffset, (int)node.TextLen)));
                break;
            case StructuredValueKind.Array:
                writer.WriteStartArray();
                for (uint i = 0; i < node.ChildCount; i++)
                {
                    uint child = edges[checked((int)(node.FirstEdge + i))];
                    WriteNode(writer, nodes, edges, utf8, child);
                }
                writer.WriteEndArray();
                break;
            case StructuredValueKind.Object:
                writer.WriteStartObject();
                for (uint i = 0; i < node.ChildCount; i++)
                {
                    uint childIndex = edges[checked((int)(node.FirstEdge + i))];
                    StructuredValueNode child = nodes[checked((int)childIndex)];
                    string key = Encoding.UTF8.GetString(utf8.Slice((int)child.KeyOffset, (int)child.KeyLen));
                    writer.WritePropertyName(key);
                    WriteNode(writer, nodes, edges, utf8, childIndex);
                }
                writer.WriteEndObject();
                break;
        }
    }
}
