using Rusty.Engine;
using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.World;

/// <summary>Live-debug adapter over the save manifest and <see cref="ExpeditionAutosave"/>: which keys are stored now, how large they are, and why autosave is due or waiting.</summary>
public sealed class SaveDebugModule : IDebugCommandModule
{
    private readonly IEngineContext engine;
    private readonly ProductStore store;
    private readonly Func<string>? autosaveReadout;

    internal SaveDebugModule(IEngineContext engine, ProductStore store, Func<string>? autosaveReadout = null)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.autosaveReadout = autosaveReadout;
    }

    [DebugCommand("craft.save.manifest", Description = "Lists every saved key with its owner and schema, and whether it and its backup are stored.")]
    public string Manifest() => string.Join("; ", SaveManifest.All.Select(key =>
        $"{key.Key} owner={key.Owner} schema={key.Schema} stored={Describe(key.Key)} backup={Describe(key.BackupKey)}"));

    [DebugCommand("craft.save.autosave", Description = "Reports the shared RustyWorlds.Saving.Autosave scheduler state: enabled, due, bad-moment reason, save count, and last reasons.")]
    public string Autosave() => autosaveReadout?.Invoke() ?? "no world";

    private string Describe(string key)
    {
        using PersistenceBlob blob = engine.Persistence.Load(new PersistenceLoadRequest(store.Store, store.KeyFor(key)));
        PersistenceBlobInfo info = engine.Persistence.DescribeBlob(blob);
        return info.Present ? $"{info.PayloadLen}B@r{info.Revision}" : "no";
    }
}
