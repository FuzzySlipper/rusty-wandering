using Rusty.Engine;

namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// The product's one persistence store, in the product's own scope. Each owner of saved state
/// reads and writes its own <see cref="SaveManifest"/> key through a <see cref="ProductSaveSlot{TState}"/>
/// over it, so the scope is opened once and closed once.
/// </summary>
internal sealed class ProductStore : IDisposable
{
    internal const string Scope = "craftsurvive";

    private readonly IEngineContext engine;
    private PersistenceStore? store;
    private volatile bool diagnosticSavesSuppressed;
    private long suppressedSaveAttempts;

    internal ProductStore(IEngineContext engine) => this.engine = engine ?? throw new ArgumentNullException(nameof(engine));

    internal PersistenceStore Store => store ??= engine.Persistence.OpenStore(new PersistenceOpenRequest(Scope));

    internal long WorldGeneration { get; set; }

    /// <summary>
    /// When <see langword="true"/>, <see cref="ProductSaveSlot{TState}.Save"/> suppresses all writes to persistence so
    /// diagnostic fast-forward, pause/step, and weather-override runs write zero bytes to world saves (#11666).
    /// </summary>
    internal bool DiagnosticSavesSuppressed
    {
        get => diagnosticSavesSuppressed;
        set => diagnosticSavesSuppressed = value;
    }

    /// <summary>Total save attempts suppressed while <see cref="DiagnosticSavesSuppressed"/> was active (#11666).</summary>
    internal long SuppressedSaveAttempts => Interlocked.Read(ref suppressedSaveAttempts);

    internal void NoteSuppressedSave() => Interlocked.Increment(ref suppressedSaveAttempts);

    internal string KeyFor(string key) => WorldGeneration == 0 || key == SaveManifest.WorldMap.Key || key == SaveManifest.WorldMap.BackupKey
        ? key : $"worlds/{WorldGeneration}/{key}";

    public void Dispose()
    {
        store?.Dispose();
        store = null;
    }
}
