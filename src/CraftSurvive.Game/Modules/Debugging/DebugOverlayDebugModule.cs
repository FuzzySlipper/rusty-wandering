using System.Globalization;
using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>
/// Live-debug command surface over <see cref="DebugOverlayHost"/> (#11665): lists registered domain overlay
/// layers as JSON and toggles them on/off cleanly without coupling to any gameplay module.
/// </summary>
public sealed class DebugOverlayDebugModule : IDebugCommandModule
{
    private readonly DebugOverlayHost host;
    private readonly Func<DebugOverlayContext?>? immediateContext;

    internal DebugOverlayDebugModule(DebugOverlayHost host, Func<DebugOverlayContext?>? immediateContext = null)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        this.immediateContext = immediateContext;
    }

    [DebugCommand("debug.overlays", Description = "Lists every registered debug overlay layer as JSON (name, group, description, on). Enable with debug.overlay.on NAME and engine.inspect.overlay show.")]
    public DebugCommandResult List() => DebugCommandResult.Success(host.DescribeJson());

    [DebugCommand("debug.overlay.on", Description = "Enables the named debug overlay layer so it publishes to the Engine inspection overlay every frame (show with engine.inspect.overlay show).")]
    public DebugCommandResult On(string name)
    {
        if (!host.TrySetEnabled(name, true))
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, $"No debug overlay layer is named '{name}'. Run debug.overlays to list available layers.");

        if (immediateContext?.Invoke() is DebugOverlayContext context)
            host.PublishLayer(name, context);

        return DebugCommandResult.Success($"{name} on.");
    }

    [DebugCommand("debug.overlay.off", Description = "Disables the named debug overlay layer and immediately clears its published Engine overlay set.")]
    public DebugCommandResult Off(string name) =>
        host.TrySetEnabled(name, false)
            ? DebugCommandResult.Success($"{name} off.")
            : DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, $"No debug overlay layer is named '{name}'. Run debug.overlays to list available layers.");

    [DebugCommand("debug.overlay.clear", Description = "Disables every currently active debug overlay layer and clears its published Engine overlay set.")]
    public DebugCommandResult Clear()
    {
        int cleared = host.ClearEnabled();
        return DebugCommandResult.Success(string.Create(CultureInfo.InvariantCulture, $"cleared {cleared} overlay(s)."));
    }
}
