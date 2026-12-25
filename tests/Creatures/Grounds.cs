using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.Feedback;
using Rusty.Engine;
using Rusty.Engine.Testing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// What every run stands on: the Engine without a window, a small world with the game's own content, and the hall the runs
/// play in. It is made once, since the world takes longest; each run has its own player, creatures and wildlife over it.
/// </summary>
internal sealed class Grounds : IDisposable
{
    /// <summary>A world this small is made in a second or two; the runs play in the hall and never look at it.</summary>
    private const int WorldMetres = 256;

    private const int HallMetres = 96, HallWallMetres = 9;

    /// <summary>The wall across the hall, and the opening in its middle that is as wide and high as a ruin's doorway.</summary>
    private const int WallZ = 60, DoorX = 47, DoorHeight = 3;

    /// <summary>
    /// The world's own workers each ask for more workers when a town may be near. With few threads to begin with they wait
    /// on each other for half a minute, until the runtime has added enough.
    /// </summary>
    private const int WorkerThreads = 64;

    /// <summary>Content the runs never draw or hear, left out so that the lane starts quickly.</summary>
    private static readonly string[] Unread = ["audio/", "music/", "people/"];

    private readonly string folder = Directory.CreateTempSubdirectory("creatures-lane-").FullName;
    private readonly EngineTestHost host;

    internal Grounds(ulong seed = TerrainConstants.DefaultSeed, int worldMetres = WorldMetres, bool saves = false)
    {
        ThreadPool.SetMinThreads(WorkerThreads, WorkerThreads);
        string root = ContentRoot();
        Dictionary<string, ReadOnlyMemory<byte>> files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => (Path: path, Name: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Where(file => !Unread.Any(skipped => file.Name.StartsWith(skipped, StringComparison.Ordinal)))
            .ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file.Path));
        host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder, Content = files });
        Content = new ProductContent(files.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray());
        (Store, Ui, Terrain) = host.Call(engine =>
        {
            ProductStore store = new(engine) { DiagnosticSavesSuppressed = !saves };
            ProductUiPublisher ui = new(engine);
            return (store, ui, new TerrainWorld(engine, Content, new TerrainConfiguration(seed, worldMetres), Frame, store, ui));
        });
        host.Call(_ => Terrain.Start());
    }

    internal ProductContent Content { get; }

    internal WorldFrame Frame { get; } = new();

    internal ProductStore Store { get; }

    internal ProductUiPublisher Ui { get; }

    internal TerrainWorld Terrain { get; }

    /// <summary>One product callback: every call into the Engine is made in one.</summary>
    internal void Call(Action<IEngineContext> call) => host.Call(call);

    internal T Call<T>(Func<IEngineContext, T> call) => host.Call(call);

    /// <summary>The block behind the wall that nothing can climb.</summary>
    internal const float LedgeX = 84, LedgeZ = 80, LedgeMetres = 3;

    private const int LedgeSide = 6;

    /// <summary>The hall: a roofed room of stone, a wall across it with one doorway, and a block behind it to stand on.</summary>
    internal static DebugRoomSpec Hall { get; } = new("hall", "Hall", "Where the recorded runs play.", VoxelSurfaceMode.GreedyCubes, AllowEditing: false, () =>
    {
        DebugRoomBuilder room = new(HallMetres, 16, HallMetres);
        room.AddEnclosedChamber(0, 0, HallMetres - 1, HallMetres - 1, BlockId.Stone, BlockId.Stone, HallWallMetres);
        room.FillBox(1, 2, WallZ, HallMetres - 2, HallWallMetres + 1, WallZ, BlockId.Stone);
        room.ClearBox(DoorX, 2, WallZ, DoorX + 1, 1 + DoorHeight, WallZ);
        room.FillBox((int)LedgeX, 2, (int)LedgeZ, (int)LedgeX + LedgeSide, 1 + (int)LedgeMetres, (int)LedgeZ + LedgeSide, BlockId.Stone);
        return room.Build(spawnFeet: new Vector3(48f, 2f, 90f));
    });

    /// <summary>The hall's doorway, in its own metres before the room is set down in its session.</summary>
    internal static RuinDoorway Doorway { get; } = new(new Vector3(DoorX + 1, 2f, WallZ + 0.5f), FacesX: false);

    public void Dispose()
    {
        host.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    private static string ContentRoot()
    {
        for (DirectoryInfo? at = new(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            string content = Path.Combine(at.FullName, "content", "game");
            if (Directory.Exists(content)) return content;
        }

        throw new DirectoryNotFoundException("The lane runs from inside the repository: no content/game above it.");
    }
}
