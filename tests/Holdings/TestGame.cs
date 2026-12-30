using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// One run of the game as far as its goods and survival tracks go: the game's own pack, sled, and
/// survival module over the Engine's own store and real saves in a folder. Open the same folder again
/// and it reads what the last run left there.
/// </summary>
internal sealed class TestGame : IDisposable
{
    private static readonly SaveIdentity Identity = new(TerrainGeneratorContract.CurrentVersion, 0x5EED_CAFE_F00DUL);

    private readonly EngineTestHost host;
    private readonly StoppableEngine engine;
    private readonly ProductStore store;
    private readonly Holdings holdings;
    private readonly WorldConditionsModule conditions;
    private const int MaximumHealth = 100;
    private readonly PlayerVitals vitals = new(MaximumHealth);

    internal TestGame(string folder, bool saves = true)
    {
        host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder });
        engine = new StoppableEngine(host.Engine);
        store = new ProductStore(engine) { DiagnosticSavesSuppressed = !saves };
        ProductUiPublisher ui = new(engine);
        conditions = new WorldConditionsModule(engine, store, Identity, sky: null, () => false, ui);
        holdings = new Holdings(engine, store, Identity);
        Survival = new SurvivalModule(
            holdings,
            vitals,
            () => false,
            () => false,
            conditions,
            ui,
            () => double.PositiveInfinity,
            () => WeatherExposure.None,
            () => string.Empty);
        // The pack only asks player and discovery for loot, first visits, and healing; food goes through the real SurvivalModule.
        Pack = new InventoryModule(holdings, Identity.Seed, Unmade<PlayerController>(), Unmade<DiscoveryModule>(), Survival, ui, new Cues());
        Play(() =>
        {
            conditions.Start();
            Survival.Start();
            Pack.Start();
            return true;
        });
    }

    internal InventoryModule Pack { get; }

    internal SurvivalModule Survival { get; }

    internal Holdings Holdings => holdings;

    internal IEngineContext Engine => engine;

    internal IEngineContext RealEngine => host.Engine;

    internal ProductStore Store => store;

    internal SaveIdentity SaveId => Identity;

    internal WorldConditionsModule Conditions => conditions;

    internal int OnSled(CatalogItem item) => holdings.OnSled(item);

    internal int SledLoad => holdings.SledLoad;

    internal double Satiety => Survival.State.Satiety;

    internal int WritesCompleted => engine.WritesCompleted;

    /// <summary>What the pack last said it did, as its readout and the screen show it.</summary>
    internal string Last => Regex.Match(Pack.Readout(), "last=(.*) restore=").Groups[1].Value;

    /// <summary>What became of the save this run found.</summary>
    internal string Restored => Regex.Match(Pack.Readout(), "restore=(.*) saves=").Groups[1].Value;

    internal T Play<T>(Func<T> does) => host.Call(_ => does());

    /// <summary>Empties the pack directly through <see cref="Holdings"/> without disturbing <see cref="Last"/> (for historical empty-pack traces).</summary>
    internal void ClearPackQuietly() => Play(() => holdings.Change(edit =>
    {
        foreach (SlotContents slot in holdings.Held(edit))
            holdings.Take(edit, new SlotChange(slot.Slot, slot.Item, slot.Count));
        return null;
    }));

    /// <summary>Stows or takes as the pack screen asks for it, and returns what the player is told.</summary>
    internal string Transfer(string op, CatalogItem item, int? count = null) => Play(() => Pack.SledTransfer(op, item.Id, count));

    /// <summary>A meal on the road, from the sled.</summary>
    internal bool EatFromSled() => Play(() => holdings.UseFromSled(ItemCatalog.Ration));

    /// <summary>Mirrors <c>MapTravel.Meal</c>: eats a ration from the pack first, then the sled, if hunger would not waste it.</summary>
    internal SurvivalState Meal(SurvivalState state) =>
        state.Satiety <= SurvivalRules.MaximumSatiety - ItemCatalog.Ration.Value
        && (Pack.Spend(ItemCatalog.Ration) || holdings.UseFromSled(ItemCatalog.Ration))
            ? SurvivalRules.Eat(state, ItemCatalog.Ration.Value)
            : state;

    /// <summary>Mirrors <c>MapTravel.SaveJourney</c>'s atomic provisions write (#12510).</summary>
    internal bool SaveJourneyProvisions() => Play(() => holdings.SaveIfUnsaved());

    /// <summary>Mirrors <c>CraftSurviveProduct.Dispose</c>'s reverse module disposal: InventoryModule before SurvivalModule (#12510).</summary>
    internal void DisposeReverseOrder() => Play(() =>
    {
        Pack.Dispose();
        Survival.Dispose();
        return true;
    });

    /// <summary>How many more writes reach the disk; the game stops at the one after them.</summary>
    internal int WritesLeft { set => engine.WritesLeft = value; }

    /// <summary>Ends an orderly run, which saves what changed.</summary>
    internal void Quit() => DisposeReverseOrder();

    /// <summary>Lets go of the Engine without saving anything, as when the game is stopped.</summary>
    public void Dispose()
    {
        Play(() => { store.Dispose(); return true; });
        host.Dispose();
    }

    /// <summary>The pack's save as it was in schema 4, before it held the survival tracks too (#12510).</summary>
    internal static byte[] OlderSave()
    {
        byte[] bytes = SaveEnvelope.Allocate(SaveManifest.PlayerInventory with { Schema = 4 }, Identity, InventoryCodec.Bounds, count: 0);
        SaveEnvelope.Seal(bytes, SaveFingerprint.Start(Identity.Seed).Value);
        return bytes;
    }

    internal static void Put(string folder, string key, byte[] bytes)
    {
        using EngineTestHost disk = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder });
        disk.Call(engine =>
        {
            using ProductStore saves = new(engine);
            engine.Persistence.Save(new PersistenceSaveRequest(saves.Store, key, PersistenceRevisionGuard.Absent, 0, bytes));
        });
    }

    internal static byte[] Get(string folder, string key)
    {
        using EngineTestHost disk = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder });
        return disk.Call(engine =>
        {
            using ProductStore saves = new(engine);
            using PersistenceBlob blob = engine.Persistence.Load(new PersistenceLoadRequest(saves.Store, key));
            return engine.Persistence.ReadBlobBytes(blob).ToArray();
        });
    }

    private static T Unmade<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
}

/// <summary>Thrown in place of the write that never happened.</summary>
internal sealed class GameStopped : Exception;

/// <summary>The Engine's own services, except that saving can be made to stop the game.</summary>
internal sealed class StoppableEngine(IEngineContext real) : EngineFake, IEngineContext, IPersistenceService
{
    internal int WritesLeft { get; set; } = int.MaxValue;
    internal int WritesCompleted { get; private set; }

    IPersistenceService IEngineContext.Persistence => this;

    PersistenceStore IPersistenceService.OpenStore(PersistenceOpenRequest request) => real.Persistence.OpenStore(request);

    PersistenceBlob IPersistenceService.Load(PersistenceLoadRequest request) => real.Persistence.Load(request);

    PersistenceBlobInfo IPersistenceService.DescribeBlob(PersistenceBlob blob) => real.Persistence.DescribeBlob(blob);

    ReadOnlyMemory<byte> IPersistenceService.ReadBlobBytes(PersistenceBlob blob) => real.Persistence.ReadBlobBytes(blob);

    PersistenceSaveReceipt IPersistenceService.Save(PersistenceSaveRequest request)
    {
        if (WritesLeft-- <= 0) throw new GameStopped();
        PersistenceSaveReceipt receipt = real.Persistence.Save(request);
        WritesCompleted++;
        return receipt;
    }
}
