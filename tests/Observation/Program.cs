using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using Rusty.Engine.Testing;

DebugOverlayContext SampleContext(Vector3 focus) => new(focus, w => w - focus);

Check.Section("DebugOverlayHost registers layers cleanly, rejects invalid/duplicate names, and costs zero work when off (#11665)", () =>
{
    List<OverlaySetRequest> published = [];
    DebugOverlayHost host = new(published.Add);

    int peopleCollects = 0;
    int creaturesCollects = 0;
    DelegateDebugOverlayLayer peopleLayer = new(
        "people.actors",
        "People",
        "Town resident beacons & routes",
        (ctx, items) =>
        {
            peopleCollects++;
            items.Add(OverlayItem.Marker(new OverlayPlace(OverlaySpace.World, 0, 0), ctx.WorldToLocal(ctx.FocusWorldPos), 0.35f, new Color(0.2f, 0.9f, 0.4f, 1f), true));
        });
    DelegateDebugOverlayLayer creaturesLayer = new(
        "creatures.labels",
        "Creatures",
        "Awake creature \"status\" labels",
        (ctx, items) =>
        {
            creaturesCollects++;
            items.Add(OverlayItem.Label(new OverlayPlace(OverlaySpace.World, 0, 0), Vector3.UnitY, "mole idle", new Color(1f, 0.9f, 0.3f, 1f), true));
        });

    host.Register(peopleLayer);
    host.Register(creaturesLayer);
    Check.Equal(2, host.RegisteredCount, "both layers register cleanly");
    Check.Equal(0, host.EnabledCount, "newly registered layers default to disabled");

    // Reject duplicate and blank names/groups.
    Check.Throws<ArgumentException>(() => host.Register(peopleLayer), "duplicate layer registration must throw");
    Check.Throws<ArgumentException>(() => new DelegateDebugOverlayLayer(" ", "People", "blank", (_, _) => { }), "blank layer name must throw");
    Check.Throws<ArgumentException>(() => new DelegateDebugOverlayLayer("people.blank", " ", "blank", (_, _) => { }), "blank layer group must throw");

    // Disabled layers incur zero Collect calls and zero PublishOverlaySet calls.
    host.Publish(SampleContext(new Vector3(10f, 5f, 20f)));
    Check.Equal(0, peopleCollects, "disabled people layer must not be collected");
    Check.Equal(0, creaturesCollects, "disabled creatures layer must not be collected");
    Check.Equal(0, published.Count, "Publish with zero enabled layers must emit zero Engine calls");

    // Enabling one layer collects and publishes ONLY that layer.
    Check.That(!host.TrySetEnabled("no.such.layer", true), "unknown layer returns false");
    Check.That(host.TrySetEnabled("people.actors", true), "known layer enables cleanly");
    Check.That(host.IsEnabled("people.actors") && !host.IsEnabled("creatures.labels"), "toggle state tracks each layer independently");

    host.Publish(SampleContext(new Vector3(10f, 5f, 20f)));
    Check.Equal(1, peopleCollects, "enabled layer is collected once per Publish");
    Check.Equal(0, creaturesCollects, "other disabled layer remains uncollected");
    Check.Equal(1, published.Count, "only enabled layer publishes to Engine");
    Check.Equal("people.actors", published[0].Name, "published set uses layer's stable name");
    Check.Equal(1, published[0].Items.Length, "published set carries collected overlay items");

    // Disabling immediately publishes an empty set so stale items disappear even while paused.
    published.Clear();
    Check.That(host.TrySetEnabled("people.actors", false), "disabling enabled layer succeeds");
    Check.Equal(1, published.Count, "disabling an active layer immediately emits an empty overlay set");
    Check.Equal("people.actors", published[0].Name, "empty clearing set matches disabled layer name");
    Check.Equal(0, published[0].Items.Length, "clearing set carries zero items");

    // Disabling an already-disabled layer is a no-op (no redundant Engine clear).
    published.Clear();
    Check.That(host.TrySetEnabled("people.actors", false), "idempotent disable succeeds");
    Check.Equal(0, published.Count, "disabling an already-off layer does not emit redundant Engine calls");

    // Unregistering an enabled layer clears it immediately; UnregisterAll clears every remaining active layer.
    host.TrySetEnabled("people.actors", true);
    host.TrySetEnabled("creatures.labels", true);
    published.Clear();
    Check.That(host.Unregister("people.actors"), "unregister removes known layer");
    Check.Equal(1, published.Count, "unregistering an enabled layer emits its empty clearing set");
    Check.Equal("people.actors", published[0].Name, "unregister clearing set names removed layer");
    Check.Equal(0, published[0].Items.Length, "unregister clearing set is empty");
    Check.Equal(1, host.RegisteredCount, "remaining layer stays registered");

    published.Clear();
    host.UnregisterAll();
    Check.Equal(1, published.Count, "UnregisterAll clears remaining enabled layer");
    Check.Equal("creatures.labels", published[0].Name, "UnregisterAll clears creatures.labels");
    Check.Equal(0, host.RegisteredCount, "UnregisterAll leaves registry empty");
    Check.Equal(0, host.EnabledCount, "UnregisterAll leaves zero enabled layers");
});

Check.Section("DebugOverlayDebugModule exposes JSON catalog, immediate paused publish, and clear commands (#11665)", () =>
{
    List<OverlaySetRequest> published = [];
    DebugOverlayHost host = new(published.Add);
    host.Register(new DelegateDebugOverlayLayer("creatures.labels", "Creatures", "Creature \"status\" labels",
        (_, items) => items.Add(OverlayItem.Label(new OverlayPlace(OverlaySpace.World, 0, 0), Vector3.Zero, "test", new Color(1, 1, 1, 1), true))));
    host.Register(new DelegateDebugOverlayLayer("people.actors", "People", "Resident beacons",
        (_, items) => items.Add(OverlayItem.Marker(new OverlayPlace(OverlaySpace.World, 0, 0), Vector3.Zero, 0.25f, new Color(0, 1, 0, 1), true))));

    DebugOverlayDebugModule module = new(host, () => SampleContext(Vector3.Zero));

    // Toggle on via command publishes immediately via immediateContext (works even when simulation is paused).
    DebugCommandResult onRes = module.On("creatures.labels");
    Check.That(onRes.Succeeded, "debug.overlay.on succeeds for registered layer");
    Check.Equal(1, published.Count, "debug.overlay.on immediately publishes layer when context is available");
    Check.Equal("creatures.labels", published[0].Name, "immediate publish targets toggled layer");
    Check.Equal(1, published[0].Items.Length, "immediate publish includes layer's items");

    // Unknown layer returns InvalidArguments cleanly.
    DebugCommandResult badOn = module.On("missing.layer");
    Check.Equal(DebugCommandStatus.InvalidArguments, badOn.Status, "debug.overlay.on rejects unknown layer with InvalidArguments");
    DebugCommandResult badOff = module.Off("missing.layer");
    Check.Equal(DebugCommandStatus.InvalidArguments, badOff.Status, "debug.overlay.off rejects unknown layer with InvalidArguments");

    // debug.overlays emits valid escaped JSON preserving registration order and toggle state.
    DebugCommandResult listRes = module.List();
    Check.That(listRes.Succeeded, "debug.overlays succeeds");
    using JsonDocument doc = JsonDocument.Parse(listRes.Message);
    JsonElement sets = doc.RootElement.GetProperty("sets");
    Check.Equal(2, sets.GetArrayLength(), "JSON catalog lists both registered layers");
    Check.Equal("creatures.labels", sets[0].GetProperty("name").GetString(), "first set preserves registration order");
    Check.Equal("Creatures", sets[0].GetProperty("group").GetString(), "group is serialized");
    Check.Equal("Creature \"status\" labels", sets[0].GetProperty("description").GetString(), "description with quotes escapes cleanly");
    Check.That(sets[0].GetProperty("on").GetBoolean(), "enabled layer reports on=true");
    Check.Equal("people.actors", sets[1].GetProperty("name").GetString(), "second set preserves registration order");
    Check.That(!sets[1].GetProperty("on").GetBoolean(), "disabled layer reports on=false");

    // debug.overlay.clear disables active overlays and publishes empty sets.
    module.On("people.actors");
    published.Clear();
    DebugCommandResult clearRes = module.Clear();
    Check.That(clearRes.Succeeded, "debug.overlay.clear succeeds");
    Check.Equal(2, published.Count, "debug.overlay.clear emits empty clearing sets for both enabled layers");
    Check.That(published.All(req => req.Items.Length == 0), "every clearing set has zero items");
    Check.Equal(0, host.EnabledCount, "host reports zero enabled layers after clear");
});

Check.Section("DebugOverlayHost publishes real OverlayItems through EngineTestHost cleanly (#11665)", () =>
{
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        DebugOverlayHost overlays = new(engine);
        overlays.Register(new DelegateDebugOverlayLayer("observation.smoke", "Observation", "EngineTestHost smoke primitives", (ctx, items) =>
        {
            Vector3 p = ctx.WorldToLocal(ctx.FocusWorldPos);
            OverlayPlace world = new(OverlaySpace.World, 0, 0);
            items.Add(OverlayItem.Marker(world, p, 0.3f, new Color(0.2f, 0.9f, 0.4f, 1f), true));
            items.Add(OverlayItem.Segment(world, p, p + new Vector3(2f, 0f, 0f), new Color(0.3f, 0.8f, 1f, 1f), true));
            items.Add(OverlayItem.WireBox(world, p + Vector3.UnitY, new Vector3(0.4f, 0.9f, 0.4f), Quaternion.Identity, new Color(1f, 0.8f, 0.2f, 1f), true));
            items.Add(OverlayItem.Label(world, p + new Vector3(0f, 2f, 0f), "smoke", new Color(1f, 1f, 1f, 1f), true));
        }));

        Check.That(overlays.TrySetEnabled("observation.smoke", true), "smoke layer enables on EngineTestHost");
        overlays.Publish(SampleContext(new Vector3(100f, 12f, -50f)));
        Check.Equal(1, overlays.EnabledCount, "smoke layer stays enabled after publish");
        overlays.UnregisterAll();
        Check.Equal(0, overlays.RegisteredCount, "UnregisterAll cleans up Engine overlay set cleanly");
    });
});

return Check.Finish("Observation");
