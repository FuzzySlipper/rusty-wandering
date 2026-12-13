using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Player;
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

Check.Section("ObserverCamera frames towns overhead, clamps pan/orbit/zoom, follows moving targets, and restores player camera cleanly (#11667)", () =>
{
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        Vector3 frameOrigin = new(-183_800f, 0f, 133_400f);
        using ObserverCamera observer = new(engine, world => world - frameOrigin);

        Check.Equal(ObserverCameraMode.Off, observer.Mode, "observer starts Off");
        Check.That(!observer.Active && !observer.Schematic && observer.Handle is null, "inactive observer allocates no Engine camera and keeps schematic off");

        // 1. Overhead town framing: snaps high above town centre at -78 deg pitch, clamped to 55..115 m.
        Vector3 portCentre = new(-183_800f, 10f, 133_400f);
        observer.EnterOverheadTown(portCentre, reachMetres: 72f);
        Check.Equal(ObserverCameraMode.OverheadTown, observer.Mode, "EnterOverheadTown sets OverheadTown mode");
        Check.That(observer.Active && observer.Handle is not null, "entering overhead allocates and activates Engine camera");
        Check.Equal(portCentre, observer.FocusWorldPos, "overhead focus centres on town pad");
        Check.That(observer.DistanceMetres is >= ObserverCamera.MinOverheadDistanceMetres and <= ObserverCamera.MaxOverheadDistanceMetres,
            $"overhead distance ({observer.DistanceMetres:F1}m) stays within 55..115 m framing band");
        Check.That(observer.EyeWorldPos.Y > portCentre.Y + 50f, $"overhead eye ({observer.EyeWorldPos.Y:F1}m) sits high above town floor ({portCentre.Y:F1}m)");

        // 2. WASD pan and wheel/key zoom + pitch clamping in OverheadTown.
        ProductInputEvent Key(KeyboardControl key, InputEdge edge) =>
            default(ProductInputEvent) with { Kind = InputEventKind.Key, Keyboard = key, Edge = edge };
        ProductInputEvent Wheel(float dy) =>
            default(ProductInputEvent) with { Kind = InputEventKind.Wheel, Y = dy };

        Vector3 focusBeforePan = observer.FocusWorldPos;
        observer.Update([Key(KeyboardControl.KeyW, InputEdge.Pressed)], hostDeltaSeconds: 0.1);
        Check.That(observer.FocusWorldPos.Z < focusBeforePan.Z - 1f, "pressing W at yaw=0 pans north (-Z)");
        observer.Update([Key(KeyboardControl.KeyW, InputEdge.Released), Key(KeyboardControl.KeyD, InputEdge.Pressed)], hostDeltaSeconds: 0.1);
        Check.That(observer.FocusWorldPos.X > focusBeforePan.X + 1f, "pressing D at yaw=0 pans east (+X)");
        observer.Update([default(ProductInputEvent) with { Kind = InputEventKind.Clear }], hostDeltaSeconds: 0.1);

        // Extreme wheel zoom clamps safely to [MinDistanceMetres, MaxDistanceMetres].
        observer.Update([Wheel(-10_000f)], hostDeltaSeconds: 0.05);
        Check.That(MathF.Abs(observer.DistanceMetres - ObserverCamera.MinDistanceMetres) < 0.01f, "zoom-in clamps at MinDistanceMetres");
        observer.Update([Wheel(10_000f)], hostDeltaSeconds: 0.05);
        Check.That(MathF.Abs(observer.DistanceMetres - ObserverCamera.MaxDistanceMetres) < 0.01f, "zoom-out clamps at MaxDistanceMetres");

        // Pose pitch clamping keeps overhead pitch in [-89, -10].
        observer.SetPose(portCentre, 80f, 45f, 30f);
        Check.That(observer.PitchRadians <= -9.9f * MathF.PI / 180f, "overhead pitch clamps below MaxOverheadPitchDegrees (-10)");

        // 3. FreeFly allows vertical Space/Shift elevation and shallower pitch up to +45 deg.
        observer.EnterFreeFly(portCentre + new Vector3(0f, 5f, 0f));
        Check.Equal(ObserverCameraMode.FreeFly, observer.Mode, "EnterFreeFly switches mode cleanly");
        float yBefore = observer.FocusWorldPos.Y;
        observer.Update([Key(KeyboardControl.Space, InputEdge.Pressed)], hostDeltaSeconds: 0.1);
        Check.That(observer.FocusWorldPos.Y > yBefore + 1f, "Space lifts focus in FreeFly mode");
        observer.SetPose(portCentre, 20f, 0f, 80f);
        Check.That(observer.PitchRadians <= (ObserverCamera.MaxFreeFlyPitchDegrees + 0.1f) * MathF.PI / 180f, "FreeFly pitch clamps at MaxFreeFlyPitchDegrees");

        // 4. Follow mode tracks moving target and holds last known position cleanly when target goes indoors/missing.
        Vector3 residentPos = portCentre + new Vector3(12f, 1.1f, -8f);
        observer.EnterFollow(new ObserverFollowTarget("abcd1234", "Margot Thibodeau", residentPos));
        Check.Equal(ObserverCameraMode.Follow, observer.Mode, "EnterFollow sets Follow mode");
        Check.Equal("abcd1234", observer.FollowTargetId, "Follow records target id");

        Vector3 movedPos = residentPos + new Vector3(5f, 0f, 3f);
        observer.Update([], hostDeltaSeconds: 0.05, id => id == "abcd1234" ? new ObserverFollowTarget(id, "Margot Thibodeau", movedPos) : null);
        Check.Equal(movedPos, observer.FocusWorldPos, "Follow mode tracks updated resident position");

        observer.Update([], hostDeltaSeconds: 0.05, _ => null);
        Check.Equal(movedPos, observer.FocusWorldPos, "Follow mode holds last known position when target temporarily disappears");

        // 5. Deactivate restores player camera exactly once; Reset clears schematic flag too.
        int restores = 0;
        observer.Schematic = true;
        observer.Deactivate(() => restores++);
        Check.Equal(ObserverCameraMode.Off, observer.Mode, "Deactivate returns to Off");
        Check.Equal(1, restores, "Deactivate invokes restorePlayerCamera once");
        Check.That(observer.Schematic, "Deactivate preserves explicit Schematic setting until toggled or reset");
        observer.Deactivate(() => restores++);
        Check.Equal(1, restores, "redundant Deactivate does not re-invoke restorePlayerCamera");

        observer.EnterOverheadTown(portCentre, 60f);
        observer.Reset(() => restores++);
        Check.That(!observer.Active && !observer.Schematic && restores == 2, "Reset clears Schematic and restores player camera");
    });
});

Check.Section("ObserverDebugModule commands switch modes, follow targets, and toggle schematic cleanly (#11667)", () =>
{
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        using ObserverCamera observer = new(engine, w => w);
        bool worldExists = true;
        (Vector3, float)? townBounds = (new Vector3(100f, 10f, 200f), 64f);
        int restores = 0;
        bool schematicCallbackState = false;
        int schematicCallbackCalls = 0;

        ObserverDebugModule module = new(
            observer,
            () => worldExists,
            () => townBounds,
            () => (new Vector3(95f, 10f, 205f), 0.5f),
            q => q.Contains("margot", StringComparison.OrdinalIgnoreCase)
                ? new ObserverFollowTarget("abcd1234", "Margot Thibodeau", new Vector3(104f, 11.1f, 198f))
                : null,
            () => restores++,
            on => { schematicCallbackState = on; schematicCallbackCalls++; });

        Check.That(module.Town().Succeeded && observer.Mode == ObserverCameraMode.OverheadTown, "debug.observe.town enters OverheadTown");
        Check.That(module.Follow("margot").Succeeded && observer.Mode == ObserverCameraMode.Follow && observer.FollowTargetLabel == "Margot Thibodeau",
            "debug.observe.follow resolves resident by name and enters Follow mode");
        Check.Equal(DebugCommandStatus.Failed, module.Follow("nobody").Status, "unmatched follow query fails cleanly");
        Check.That(module.Schematic("on").Succeeded && observer.Schematic && schematicCallbackState && schematicCallbackCalls == 1,
            "debug.observe.schematic on toggles Schematic and notifies host");
        Check.That(module.Schematic("read").Succeeded && module.Readout().Message.Contains("schematic=on", StringComparison.Ordinal),
            "debug.observe.schematic read and readout report schematic=on");
        Check.That(module.Schematic("off").Succeeded && !observer.Schematic && !schematicCallbackState,
            "debug.observe.schematic off clears Schematic cleanly");
        Check.Equal(DebugCommandStatus.InvalidArguments, module.Schematic("bogus").Status, "invalid schematic state returns InvalidArguments");
        Check.Equal(DebugCommandStatus.InvalidArguments, module.Mode("bogus").Status, "invalid mode returns InvalidArguments");
        Check.That(module.Mode("off").Succeeded && !observer.Active && restores == 1, "debug.observe.mode off restores player camera");

        townBounds = null;
        Check.Equal(DebugCommandStatus.Failed, module.Town().Status, "debug.observe.town refuses cleanly when no stood town is active");
        Check.That(module.Mode("overhead").Succeeded && observer.Mode == ObserverCameraMode.OverheadTown,
            "debug.observe.mode overhead falls back to player position when no town stands");
        worldExists = false;
        Check.Equal(DebugCommandStatus.Failed, module.Mode("free").Status, "commands refuse cleanly when no world exists");
    });
});

Check.Section("Entering ObserverCamera clears published player input facts so sprint and actions never repeat while anchored (#11667 R11667-1)", () =>
{
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        using ObserverCamera observer = new(engine, w => w);
        PlayerInputState playerInput = new();

        static ProductInputEvent KeyEvent(KeyboardControl key, InputEdge edge) =>
            default(ProductInputEvent) with { Kind = InputEventKind.Key, Keyboard = key, Edge = edge };

        // 1. Update player input with sprint + movement + one-shot Use / Attack / Cast / HotbarPick / BrushRadius bump.
        ProductInputEvent[] activeInputs =
        [
            KeyEvent(KeyboardControl.KeyW, InputEdge.Held),
            KeyEvent(KeyboardControl.ShiftLeft, InputEdge.Held),
            KeyEvent(KeyboardControl.KeyR, InputEdge.Pressed),
            KeyEvent(KeyboardControl.KeyJ, InputEdge.Pressed),
            KeyEvent(KeyboardControl.KeyC, InputEdge.Pressed),
            KeyEvent(KeyboardControl.KeyB, InputEdge.Pressed),
            KeyEvent(KeyboardControl.Digit2, InputEdge.Pressed),
        ];
        PlayerInputFrame beforeObserver = playerInput.Consume(activeInputs, 1f / 60f);
        Check.That(beforeObserver.IsSprinting && playerInput.LastFrame.IsSprinting, "non-neutral input produces active sprinting before observation");
        Check.That(playerInput.LastFrame.UseRequested && playerInput.LastFrame.AttackRequested && playerInput.LastFrame.CastRequested,
            "non-neutral input sets UseRequested, AttackRequested, and CastRequested");
        Check.Equal(1, playerInput.LastFrame.HotbarPick, "Digit2 selects hotbar slot 1");
        int bumpedBrush = playerInput.LastFrame.BrushRadius;
        Check.That(bumpedBrush != PlayerConstants.DefaultBrushRadius || PlayerConstants.MaximumBrushRadius == PlayerConstants.MinimumBrushRadius,
            "KeyB adjusts brush radius");

        // 2. Activate ObserverCamera and clear player input (exact CraftSurviveProduct.Update anchored-player sequence).
        observer.EnterOverheadTown(new Vector3(50f, 10f, 50f), 40f);
        Check.That(observer.Active, "observer camera activates cleanly");

        Vector3 startFocus = observer.FocusWorldPos;
        for (int frame = 0; frame < 5; frame++)
        {
            playerInput.Reset();
            PlayerInputFrame anchored = playerInput.LastFrame;
            Check.That(!anchored.IsSprinting && !anchored.SprintRequested && anchored.PlanarIntent == Vector2.Zero,
                $"anchored frame {frame}: sprint and movement intent stay neutral");
            Check.That(!anchored.UseRequested && !anchored.AttackRequested && !anchored.CastRequested,
                $"anchored frame {frame}: Use/Attack/Cast never repeat while anchored");
            Check.Equal(-1, anchored.HotbarPick, $"anchored frame {frame}: HotbarPick keeps -1 no-selection sentinel");
            Check.Equal(0, anchored.HotbarSteps, $"anchored frame {frame}: HotbarSteps is 0");
            Check.That(anchored.Edit is null && !anchored.BuildModeToggle && anchored.PieceSteps == 0 && anchored.MaterialSteps == 0,
                $"anchored frame {frame}: edit/build requests stay cleared");
            Check.Equal(bumpedBrush, anchored.BrushRadius, $"anchored frame {frame}: brush radius is preserved");

            // Observer camera still accepts its own live navigation input while player input stays neutral.
            InputEdge edge = frame == 0 ? InputEdge.Pressed : InputEdge.Held;
            ProductInputEvent[] obsEvents =
            [
                KeyEvent(KeyboardControl.KeyW, edge),
                KeyEvent(KeyboardControl.ShiftLeft, edge),
            ];
            observer.Update(obsEvents, 0.1d, _ => null);
        }

        Check.That(Vector3.Distance(startFocus, observer.FocusWorldPos) > 1f,
            "observer camera navigates smoothly while anchored player input facts remain neutral");
    });
});

return Check.Finish("Observation");
