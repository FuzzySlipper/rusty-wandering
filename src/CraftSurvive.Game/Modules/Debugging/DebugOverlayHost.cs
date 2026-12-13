using System.Numerics;
using System.Text;
using System.Text.Json;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>
/// Read-only per-frame spatial context supplied to enabled <see cref="IDebugOverlayLayer"/> instances (#11665).
/// Decouples overlay layers from <c>WorldFrame</c>, <c>PlayerController</c>, and future observer cameras.
/// </summary>
internal readonly record struct DebugOverlayContext(
    Vector3 FocusWorldPos,
    Func<Vector3, Vector3> WorldToLocal);

/// <summary>
/// One domain-owned debug overlay layer published onto the Engine's inspection overlay surface (#11665).
/// Implementations are registered with <see cref="DebugOverlayHost"/> and only invoked while toggled on,
/// keeping disabled layers at zero runtime cost.
/// </summary>
internal interface IDebugOverlayLayer
{
    /// <summary>Unique overlay set name (e.g. <c>"creatures.labels"</c>, <c>"people.actors"</c>).</summary>
    string Name { get; }

    /// <summary>Domain group shown in the Developer Shell UI (e.g. <c>"Creatures"</c>, <c>"People"</c>).</summary>
    string Group { get; }

    /// <summary>Short plain-English summary of what this layer draws.</summary>
    string Description { get; }

    /// <summary>Appends this frame's overlay primitives to <paramref name="items"/>. Called only while enabled.</summary>
    void Collect(DebugOverlayContext context, List<OverlayItem> items);
}

/// <summary>Lightweight delegate-backed <see cref="IDebugOverlayLayer"/> for stateless or owner-backed layers (#11665).</summary>
internal sealed class DelegateDebugOverlayLayer : IDebugOverlayLayer
{
    private readonly Action<DebugOverlayContext, List<OverlayItem>> collect;

    internal DelegateDebugOverlayLayer(
        string name,
        string group,
        string description,
        Action<DebugOverlayContext, List<OverlayItem>> collect)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Overlay layer name must not be empty.", nameof(name));
        if (string.IsNullOrWhiteSpace(group)) throw new ArgumentException("Overlay layer group must not be empty.", nameof(group));
        Name = name.Trim();
        Group = group.Trim();
        Description = description ?? "";
        this.collect = collect ?? throw new ArgumentNullException(nameof(collect));
    }

    public string Name { get; }
    public string Group { get; }
    public string Description { get; }

    public void Collect(DebugOverlayContext context, List<OverlayItem> items) => collect(context, items);
}

/// <summary>Immutable descriptor of one registered debug overlay layer and its current toggle state (#11665).</summary>
internal readonly record struct DebugOverlayDescriptor(
    string Name,
    string Group,
    string Description,
    bool Enabled);

/// <summary>
/// Modular registry and publisher for domain-owned 3D debug overlays (#11665).
/// Replaces ad-hoc <c>PublishOverlaySet</c> calls with one uniform owner: disabled layers cost zero work,
/// disabling or unregistering a layer immediately clears its Engine overlay set, and <see cref="DescribeJson"/>
/// feeds auto-discovered layer controls in the Developer Shell UI.
/// </summary>
internal sealed class DebugOverlayHost
{
    private readonly Action<OverlaySetRequest> publish;
    private readonly List<IDebugOverlayLayer> order = [];
    private readonly Dictionary<string, IDebugOverlayLayer> byName = new(StringComparer.Ordinal);
    private readonly HashSet<string> enabled = new(StringComparer.Ordinal);
    private readonly List<OverlayItem> scratch = [];

    internal DebugOverlayHost(IEngineContext engine)
        : this((engine ?? throw new ArgumentNullException(nameof(engine))).Graphics.PublishOverlaySet)
    {
    }

    internal DebugOverlayHost(Action<OverlaySetRequest> publish) =>
        this.publish = publish ?? throw new ArgumentNullException(nameof(publish));

    internal int RegisteredCount => order.Count;
    internal int EnabledCount => enabled.Count;

    /// <summary>Registers a domain-owned overlay layer. Throws if <see cref="IDebugOverlayLayer.Name"/> is blank or already registered.</summary>
    internal void Register(IDebugOverlayLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (string.IsNullOrWhiteSpace(layer.Name))
            throw new ArgumentException("Overlay layer name must not be empty.", nameof(layer));
        if (string.IsNullOrWhiteSpace(layer.Group))
            throw new ArgumentException($"Overlay layer '{layer.Name}' must declare a non-empty group.", nameof(layer));
        if (!byName.TryAdd(layer.Name, layer))
            throw new ArgumentException($"Debug overlay layer '{layer.Name}' is already registered.", nameof(layer));

        order.Add(layer);
    }

    /// <summary>Unregisters a layer by name, immediately publishing an empty set if it was enabled.</summary>
    internal bool Unregister(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !byName.Remove(name, out IDebugOverlayLayer? layer))
            return false;

        order.Remove(layer);
        if (enabled.Remove(name))
            publish(new OverlaySetRequest(name, [], []));
        return true;
    }

    /// <summary>Disables every currently enabled layer and publishes an empty set for each, returning how many were cleared.</summary>
    internal int ClearEnabled()
    {
        if (enabled.Count == 0) return 0;
        int cleared = 0;
        foreach (IDebugOverlayLayer layer in order)
        {
            if (enabled.Remove(layer.Name))
            {
                publish(new OverlaySetRequest(layer.Name, [], []));
                cleared++;
            }
        }

        enabled.Clear();
        return cleared;
    }

    /// <summary>Clears all enabled overlays and removes every registered layer (for world teardown / disposal).</summary>
    internal void UnregisterAll()
    {
        ClearEnabled();
        order.Clear();
        byName.Clear();
    }

    /// <summary>Returns whether a registered layer is currently enabled.</summary>
    internal bool IsEnabled(string name) => !string.IsNullOrWhiteSpace(name) && enabled.Contains(name);

    /// <summary>
    /// Enables or disables a registered layer by name. Returns <see langword="false"/> if no layer matches.
    /// Turning an enabled layer off immediately publishes an empty <see cref="OverlaySetRequest"/> so stale
    /// items disappear even while simulation is paused.
    /// </summary>
    internal bool TrySetEnabled(string name, bool on)
    {
        if (string.IsNullOrWhiteSpace(name) || !byName.ContainsKey(name))
            return false;

        if (on)
        {
            enabled.Add(name);
            return true;
        }

        if (enabled.Remove(name))
            publish(new OverlaySetRequest(name, [], []));
        return true;
    }

    /// <summary>Collects and publishes a single enabled layer immediately (e.g. when toggled on while paused).</summary>
    internal bool PublishLayer(string name, DebugOverlayContext context)
    {
        if (!enabled.Contains(name) || !byName.TryGetValue(name, out IDebugOverlayLayer? layer))
            return false;

        scratch.Clear();
        layer.Collect(context, scratch);
        publish(new OverlaySetRequest(layer.Name, [.. scratch], []));
        return true;
    }

    /// <summary>Collects and publishes every enabled layer in registration order. No-op when zero layers are enabled.</summary>
    internal void Publish(DebugOverlayContext context)
    {
        if (enabled.Count == 0) return;

        foreach (IDebugOverlayLayer layer in order)
        {
            if (!enabled.Contains(layer.Name)) continue;
            scratch.Clear();
            layer.Collect(context, scratch);
            publish(new OverlaySetRequest(layer.Name, [.. scratch], []));
        }
    }

    /// <summary>Returns descriptors for every registered layer in registration order.</summary>
    internal IReadOnlyList<DebugOverlayDescriptor> Describe()
    {
        if (order.Count == 0) return [];
        DebugOverlayDescriptor[] descriptors = new DebugOverlayDescriptor[order.Count];
        for (int i = 0; i < order.Count; i++)
        {
            IDebugOverlayLayer layer = order[i];
            descriptors[i] = new DebugOverlayDescriptor(layer.Name, layer.Group, layer.Description, enabled.Contains(layer.Name));
        }

        return descriptors;
    }

    /// <summary>Serializes the registered overlay catalog and toggle states as JSON for console and Developer Shell UI.</summary>
    internal string DescribeJson()
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("sets");
            foreach (IDebugOverlayLayer layer in order)
            {
                writer.WriteStartObject();
                writer.WriteString("name", layer.Name);
                writer.WriteString("group", layer.Group);
                writer.WriteString("description", layer.Description);
                writer.WriteBoolean("on", enabled.Contains(layer.Name));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
