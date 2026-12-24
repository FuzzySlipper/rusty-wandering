using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// One run of the game as far as its goods go: the game's own pack and sled over the Engine's own store and real saves in
/// a folder. Open the same folder again and it reads what the last run left there.
/// </summary>
internal sealed class TestGame : IDisposable
{
    private const string SledTexture = "textures/props/sled.png";
    private static readonly SaveIdentity Identity = new(TerrainGeneratorContract.CurrentVersion, 0x5EED_CAFE_F00DUL);
    private static readonly Vector2 Home = new(8, 8);

    private readonly EngineTestHost host;
    private readonly StoppableEngine engine;
    private readonly ProductStore store;
    private readonly SledStore sled;
    private readonly InventoryModule pack;

    internal TestGame(string folder, bool saves = true)
    {
        byte[] texture = File.ReadAllBytes(ContentPath(SledTexture));
        host = EngineTestHost.Create(new EngineTestHostOptions
        {
            PersistenceRoot = folder,
            Content = new Dictionary<string, ReadOnlyMemory<byte>> { [SledTexture] = texture },
        });
        engine = new StoppableEngine(host.Engine);
        store = new ProductStore(engine) { DiagnosticSavesSuppressed = !saves };
        ProductContent content = new(new[] { new ProductContentFile(Encoding.UTF8.GetBytes(SledStore.ModelPath), File.ReadAllBytes(ContentPath(SledStore.ModelPath))) });
        (sled, pack) = host.Call(_ =>
        {
            SledStore madeSled = new(engine, content, store, Identity, Home);
            madeSled.Start();
            // The pack only asks these three for things that no check here does: loot, first visits, eating and healing.
            InventoryModule madePack = new(engine, store, Identity, Unmade<PlayerController>(), Unmade<DiscoveryModule>(), Unmade<SurvivalModule>(),
                new ProductUiPublisher(engine), new Cues());
            madePack.Start();
            return (madeSled, madePack);
        });
    }

    internal InventoryModule Pack => pack;

    internal int OnSled(CatalogItem item) => sled.Sled.Count(item);

    internal int SledLoad => sled.Sled.Load;

    /// <summary>What the pack last said it did, as its readout and the screen show it.</summary>
    internal string Last => Regex.Match(pack.Readout(), "last=(.*) restore=").Groups[1].Value;

    internal T Play<T>(Func<T> does) => host.Call(_ => does());

    /// <summary>Stows or takes as the pack screen asks for it, and returns what the player is told.</summary>
    internal string Transfer(string op, CatalogItem item, int? count = null) => Play(() => new SledLoading(sled, pack).Transfer(op, item.Id, count));

    /// <summary>Lets this many more writes reach the disk, then stops the game at the next one.</summary>
    internal void StopAfter(int writes) => engine.WritesLeft = writes;

    /// <summary>Ends an orderly run, which saves the pack.</summary>
    internal void Quit()
    {
        Play(() => { pack.Dispose(); return true; });
        Dispose();
    }

    /// <summary>Lets go of the Engine without saving anything, as when the game is stopped.</summary>
    public void Dispose()
    {
        Play(() => { sled.Dispose(); store.Dispose(); return true; });
        host.Dispose();
    }

    private static T Unmade<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static string ContentPath(string file) => Path.Combine(AppContext.BaseDirectory, "content", file);
}

/// <summary>Thrown in place of the write that never happened.</summary>
internal sealed class GameStopped : Exception;

/// <summary>The Engine's own services, except that saving can be made to stop the game.</summary>
internal sealed class StoppableEngine(IEngineContext real) : EngineFake, IEngineContext, IPersistenceService
{
    internal int WritesLeft { get; set; } = int.MaxValue;

    IGraphicsService IEngineContext.Graphics => real.Graphics;

    IPersistenceService IEngineContext.Persistence => this;

    PersistenceStore IPersistenceService.OpenStore(PersistenceOpenRequest request) => real.Persistence.OpenStore(request);

    PersistenceBlob IPersistenceService.Load(PersistenceLoadRequest request) => real.Persistence.Load(request);

    PersistenceBlobInfo IPersistenceService.DescribeBlob(PersistenceBlob blob) => real.Persistence.DescribeBlob(blob);

    ReadOnlyMemory<byte> IPersistenceService.ReadBlobBytes(PersistenceBlob blob) => real.Persistence.ReadBlobBytes(blob);

    PersistenceSaveReceipt IPersistenceService.Save(PersistenceSaveRequest request)
    {
        if (WritesLeft-- <= 0) throw new GameStopped();
        return real.Persistence.Save(request);
    }
}
