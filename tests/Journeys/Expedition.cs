using System.Diagnostics;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// The whole game without a window, played by what the UI sends it: its own update, one step at a time, over a world already
/// made and saved in a folder of its own.
/// </summary>
internal sealed class Expedition : IDisposable
{
    /// <summary>A world with flat tundra half a kilometre from home, and as small as holds a journey there.</summary>
    private const ulong Seed = 95;

    private const int WorldMetres = 2048;

    internal const uint StepsPerSecond = 60;

    /// <summary>As in the lane of the creatures: the world's workers ask for more workers, and wait on each other when there are few.</summary>
    private const int WorkerThreads = 64;

    /// <summary>What no run hears. The game does without, and a sound begun here would never end.</summary>
    private const string Unread = "audio/";

    private static readonly Lazy<IReadOnlyDictionary<string, ReadOnlyMemory<byte>>> Content = new(Read);

    internal static IReadOnlyDictionary<string, ReadOnlyMemory<byte>> LoadContent() => Content.Value;

    private static readonly Lazy<WorldMap> World = new(() => WorldMapGenerator.Generate(new TerrainConfiguration(Seed, WorldMetres)));

    private readonly string folder = Directory.CreateTempSubdirectory("journeys-lane-").FullName;
    private EngineTestHost host;
    private CraftSurviveProduct game;
    private ulong step;

    internal Expedition()
    {
        ThreadPool.SetMinThreads(WorkerThreads, WorkerThreads);
        host = Host();
        host.Call(engine =>
        {
            ProductSaveSlot<WorldMapSave> slot = new(engine, new ProductStore(engine), SaveManifest.WorldMap, new WorldMapCodec());
            Check.That(slot.Save(new WorldMapSave(1, World.Value)), "the world is saved for the game to find");
        });
        game = Begin();
    }

    internal CraftSurviveProduct Game => game;

    internal Vector2 PlayerAt => new(game.SeenFeet.X, game.SeenFeet.Z);

    /// <summary>The game is closed and begun again over what it saved.</summary>
    internal void CloseAndBegin()
    {
        End();
        host = Host();
        game = Begin();
    }

    /// <summary>A button of the UI: what it sends the game, taken in by the next update.</summary>
    internal void Press(string action, string more = "") => PressAll((action, more));

    /// <summary>Sends one keyboard edge into the next update (used by live crouch/movement checks, #13244).</summary>
    internal void Key(KeyboardControl key, InputEdge edge) => Update(1, default(ProductInputEvent) with
    {
        Kind = InputEventKind.Key,
        Keyboard = key,
        Edge = edge,
    });

    /// <summary>Buttons pressed so quickly that one update takes in all of them.</summary>
    internal void PressAll(params (string Action, string More)[] buttons) => Update(1, [.. buttons.Select(button => default(ProductInputEvent) with
    {
        Kind = InputEventKind.DirectProductPayload,
        ValueKind = InputValueKind.ProductPayload,
        Phase = InputPhase.DirectUi,
        Provenance = InputProvenance.DirectUi,
        PayloadContract = Encoding.UTF8.GetBytes(CraftSurviveProduct.SeenWorldContract),
        PayloadData = Encoding.UTF8.GetBytes($"{{\"action\":\"{button.Action}\"{(button.More.Length > 0 ? "," + button.More : "")}}}"),
    })]);

    internal T Ask<T>(Func<CraftSurviveProduct, T> ask) => host.Call(_ => ask(game));

    /// <summary>The game goes on for a while, or until something is so.</summary>
    /// <param name="asPlayed">Whether an update takes the time it does in play, so that the ground, which is made beside the updates, loads no later in the game's time.</param>
    internal bool Wait(double seconds, Func<bool>? until = null, bool asPlayed = false)
    {
        for (int i = 0; i < seconds * StepsPerSecond; i++)
        {
            if (until?.Invoke() == true) return true;
            long begun = Stopwatch.GetTimestamp();
            Update(1);
            TimeSpan left = TimeSpan.FromSeconds(1d / StepsPerSecond) - Stopwatch.GetElapsedTime(begun);
            if (asPlayed && left > TimeSpan.Zero) Thread.Sleep(left);
        }

        return until?.Invoke() ?? true;
    }

    public void Dispose()
    {
        End();
        Directory.Delete(folder, recursive: true);
    }

    private void Update(uint steps, params ProductInputEvent[] input)
    {
        ProductUpdateFacts facts = new(ProductLifecycleState.Running, 1, 1, step * (1_000_000_000ul / StepsPerSecond), step, StepsPerSecond, steps, 0, 1d / StepsPerSecond);
        host.Call(_ => { game.Update(new ProductUpdate(facts, input)); });
        step += steps;
    }

    private EngineTestHost Host() => EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder, Content = Content.Value });

    private CraftSurviveProduct Begin()
    {
        step = 0;
        return host.Call(engine =>
        {
            ProductContent content = new(Content.Value.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray(), engine.Content);
            CraftSurviveProduct made = new(new ProductCreateContext(engine, content,
                new ProductInputConfiguration(new InputBinding(1, 1, 1), new InputContext(default), default, default)));
            made.Start();
            return made;
        });
    }

    private void End()
    {
        host.Call(_ => game.Dispose());
        host.Dispose();
    }

    private static IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Read()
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
