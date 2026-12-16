using System.Numerics;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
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

        Vector3 prevFocus = observer.FocusWorldPos;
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

            // Observer camera keeps moving on BOTH Pressed (frame 0) and subsequent Held frames (frames 1..4) (#11667 R11667-2).
            InputEdge edge = frame == 0 ? InputEdge.Pressed : InputEdge.Held;
            ProductInputEvent[] obsEvents =
            [
                KeyEvent(KeyboardControl.KeyW, edge),
                KeyEvent(KeyboardControl.KeyQ, edge),
                KeyEvent(KeyboardControl.ShiftLeft, edge),
            ];
            float prevYaw = observer.YawRadians;
            observer.Update(obsEvents, 0.1d, _ => null);
            Check.That(Vector3.Distance(prevFocus, observer.FocusWorldPos) > 1f,
                $"observer frame {frame} ({edge}): continuous pan advances focus on held input (R11667-2)");
            Check.That(MathF.Abs(observer.YawRadians - prevYaw) > 0.05f,
                $"observer frame {frame} ({edge}): continuous keyboard orbit advances yaw on held input (R11667-2)");
            prevFocus = observer.FocusWorldPos;
        }

        // Releasing keys stops observer pan and orbit cleanly on subsequent frames (#11667 R11667-2).
        Vector3 focusAtRelease = observer.FocusWorldPos;
        float yawAtRelease = observer.YawRadians;
        observer.Update(
            [KeyEvent(KeyboardControl.KeyW, InputEdge.Released), KeyEvent(KeyboardControl.KeyQ, InputEdge.Released), KeyEvent(KeyboardControl.ShiftLeft, InputEdge.Released)],
            0.1d,
            _ => null);
        Check.Equal(focusAtRelease, observer.FocusWorldPos, "releasing W stops observer pan immediately");
        Check.Equal(yawAtRelease, observer.YawRadians, "releasing Q stops observer orbit immediately");
        observer.Update([], 0.1d, _ => null);
        Check.Equal(focusAtRelease, observer.FocusWorldPos, "observer stays stationary after release");
    });
});

Check.Section("StartupMenu boots on Title, resolves DebugStartPresets, and publishes JSON catalogs to ProductUiProjection (#11669)", () =>
{
    StartupMenu menu = new();
    Check.Equal(StartupPhase.Title, menu.Phase, "StartupMenu boots in StartupPhase.Title");
    Check.That(menu.OnTitle, "OnTitle is true on boot");
    Check.That(menu.EnterPlay() && !menu.OnTitle && menu.Phase == StartupPhase.Playing, "EnterPlay transitions Title -> Playing");
    Check.That(!menu.EnterPlay(), "EnterPlay is idempotent when already Playing");
    Check.That(menu.ReturnToTitle() && menu.OnTitle && menu.Phase == StartupPhase.Title, "ReturnToTitle transitions Playing -> Title");

    // Verify all product-declared default presets resolve case-insensitively and serialize to valid JSON.
    int expectedPresetCount = 7 + DebugRoomCatalog.All.Count;
    Check.Equal(expectedPresetCount, menu.Presets.Count, $"DefaultPresets declares 7 town/study presets + {DebugRoomCatalog.All.Count} Debug Rooms");
    foreach (string id in new[]
    {
        StartupMenu.PortLeeObserverId,
        StartupMenu.PortLeeWalkId,
        StartupMenu.AlderReachId,
        StartupMenu.CedarRunId,
        DebugRoomCatalog.FootingLabId,
        DebugRoomCatalog.HardnessLabId,
        StartupMenu.StudyCanyonId,
        StartupMenu.StudyUplandsId,
        StartupMenu.StudyTundraId,
    })
    {
        Check.That(menu.FindPreset(id) is not null && menu.FindPreset(id.ToUpperInvariant()) is not null,
            $"preset '{id}' resolves case-insensitively");
    }

    using (JsonDocument doc = JsonDocument.Parse(menu.DescribePresetsJson()))
    {
        JsonElement arr = doc.RootElement.GetProperty("presets");
        Check.Equal(expectedPresetCount, arr.GetArrayLength(), $"DescribePresetsJson lists all {expectedPresetCount} presets");
        JsonElement first = arr[0];
        Check.Equal(StartupMenu.PortLeeObserverId, first.GetProperty("id").GetString(), "first preset is Port Lee Overhead Observer");
        Check.Equal("overhead", first.GetProperty("camera").GetString(), "observer preset reports overhead camera");
        Check.Equal(2, first.GetProperty("defaultOverlays").GetArrayLength(), "observer preset declares default overlays");
    }

    // Default launch plan vs custom overrides.
    DebugStartPlan defaultObserver = menu.ResolveLaunch(StartupMenu.PortLeeObserverId);
    Check.Equal(DebugStartDestinationKind.Town, defaultObserver.Preset.DestinationKind, "Port Lee observer targets Town");
    Check.Equal(DebugStartCameraKind.OverheadTown, defaultObserver.Preset.Camera, "Port Lee observer uses OverheadTown");
    Check.Equal(6.0, defaultObserver.StartHour, "Port Lee observer defaults to 06:00 dawn");
    Check.Equal(15d, defaultObserver.TimeScale, "Port Lee observer defaults to 15x fast-forward");
    Check.Equal("auto", defaultObserver.WeatherPreset, "Port Lee observer defaults to auto weather");
    Check.That(!defaultObserver.Schematic, "Port Lee observer defaults to schematic off");
    Check.That(defaultObserver.Overlays.SequenceEqual(["people.actors", "people.anchors"]), "Port Lee observer defaults to people.actors + people.anchors");

    DebugStartPlan overridden = menu.ResolveLaunch(
        StartupMenu.PortLeeObserverId,
        new DebugStartLaunchOptions(
            StartHour: 18.5,
            WeatherPreset: "HEAVY-RAIN",
            TimeScale: 30d,
            Schematic: true,
            Overlays: ["people.actors", "people.nav", "people.actors", " "]));
    Check.Equal(18.5, overridden.StartHour, "override hour applied");
    Check.Equal("heavy-rain", overridden.WeatherPreset, "override weather normalized");
    Check.Equal(30d, overridden.TimeScale, "override time scale applied");
    Check.That(overridden.Schematic, "override schematic applied");
    Check.That(overridden.Overlays.SequenceEqual(["people.actors", "people.nav"]), "override overlays trimmed and deduplicated");

    // Validation failures throw FormatException cleanly.
    Check.Throws<FormatException>(() => menu.ResolveLaunch("no-such-preset"), "unknown preset rejected");
    Check.Throws<FormatException>(() => menu.ResolveLaunch(StartupMenu.PortLeeWalkId, new DebugStartLaunchOptions(StartHour: 24d)), "hour=24 rejected");
    Check.Throws<FormatException>(() => menu.ResolveLaunch(StartupMenu.PortLeeWalkId, new DebugStartLaunchOptions(StartHour: -0.5)), "negative hour rejected");
    Check.Throws<FormatException>(() => menu.ResolveLaunch(StartupMenu.PortLeeWalkId, new DebugStartLaunchOptions(WeatherPreset: "monsoon")), "unknown weather rejected");
    Check.Throws<FormatException>(() => menu.ResolveLaunch(StartupMenu.PortLeeWalkId, new DebugStartLaunchOptions(TimeScale: 99d)), "scale > 60 rejected");

    // ProductUiProjection publishes menuTitle, menuHasWorld, menuDebugStarts, and menuOverlayLayers cleanly.
    DebugOverlayHost overlayHost = new(_ => { });
    overlayHost.Register(new DelegateDebugOverlayLayer("people.actors", "People", "Actor beacons", (_, _) => { }));
    overlayHost.Register(new DelegateDebugOverlayLayer("people.anchors", "People", "Town anchors", (_, _) => { }));
    UiValue projected = ProductUiProjection.Create(
        sceneFacts: null, player: null, discovery: null, actions: null, conditions: null, survival: null, inventory: null, dungeon: null,
        menu: new GameMenuUiFacts(
            Paused: false,
            QuitAvailable: true,
            OnTitle: menu.OnTitle,
            HasWorld: true,
            DebugStartsJson: menu.DescribePresetsJson(),
            OverlayLayersJson: overlayHost.DescribeJson()));

    Dictionary<string, double> numFields = [];
    Dictionary<string, string> strFields = [];
    ReadOnlySpan<StructuredValueNode> nodes = projected.Nodes.Span;
    ReadOnlySpan<byte> utf8 = projected.Utf8.Span;
    for (int i = 1; i < nodes.Length; i++)
    {
        StructuredValueNode node = nodes[i];
        string key = System.Text.Encoding.UTF8.GetString(utf8.Slice((int)node.KeyOffset, (int)node.KeyLen));
        if (node.Kind == StructuredValueKind.Number)
            numFields[key] = node.NumberValue;
        else if (node.Kind == StructuredValueKind.String)
            strFields[key] = System.Text.Encoding.UTF8.GetString(utf8.Slice((int)node.TextOffset, (int)node.TextLen));
    }

    Check.Equal(1d, numFields["menuTitle"], "ProductUiProjection publishes menuTitle=1 while on Title");
    Check.Equal(0d, numFields["menuPaused"], "ProductUiProjection publishes menuPaused=0");
    Check.Equal(1d, numFields["menuHasWorld"], "ProductUiProjection publishes menuHasWorld=1");
    Check.That(strFields["menuDebugStarts"].Contains(StartupMenu.PortLeeObserverId, StringComparison.Ordinal),
        "ProductUiProjection publishes product-declared DebugStartsJson");
    Check.That(strFields["menuOverlayLayers"].Contains("people.actors", StringComparison.Ordinal),
        "ProductUiProjection publishes registered OverlayLayersJson");
});

Check.Section("Production DebugStartLauncher applies destination, camera, overlays, time, weather, and separate-space cleanup cleanly (#11669 R11669-1, R11669-2)", () =>
{
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        StartupMenu menu = new();
        SimulationTimeControl time = new();
        using ProductStore store = new(engine);
        using ObserverCamera observer = new(engine, w => w);
        List<OverlaySetRequest> publishedOverlays = [];
        DebugOverlayHost overlays = new(publishedOverlays.Add);
        overlays.Register(new DelegateDebugOverlayLayer("people.actors", "People", "Resident beacons",
            (ctx, items) => items.Add(OverlayItem.Marker(new OverlayPlace(OverlaySpace.World, 0, 0), ctx.WorldToLocal(ctx.FocusWorldPos), 0.3f, new Color(0.2f, 0.9f, 0.4f, 1f), true))));
        overlays.Register(new DelegateDebugOverlayLayer("people.anchors", "People", "Town anchors",
            (ctx, items) => items.Add(OverlayItem.Marker(new OverlayPlace(OverlaySpace.World, 0, 0), ctx.WorldToLocal(ctx.FocusWorldPos), 0.3f, new Color(0.9f, 0.8f, 0.2f, 1f), true))));

        bool inDungeon = false;
        bool inLandscapeStudy = false;
        bool allowLandscape = true;
        int leaveSeparateSpaceCalls = 0;
        int closeTransientCalls = 0;
        int clearPlayerInputCalls = 0;
        int playerCamRestores = 0;
        int onLaunchedCalls = 0;
        string? lastVisitedLandscape = null;
        string? lastGotoTown = null;
        double? lastSetHour = null;
        CraftSurvive.Game.Modules.Weather.EnvironmentChannels? appliedWeather = null;
        bool schematicClutterHidden = false;

        // Wire the REAL production DebugStartLauncher; fake only host side effects and assert every call.
        DebugStartLauncher launcher = new(
            menu,
            time,
            observer,
            overlays,
            new DebugStartHostHooks(
                CloseTransientSurfaces: () => closeTransientCalls++,
                IsInSeparateSpace: () => inDungeon || inLandscapeStudy,
                LeaveSeparateSpace: () =>
                {
                    leaveSeparateSpaceCalls++;
                    inDungeon = false;
                    inLandscapeStudy = false;
                },
                VisitLandscape: target =>
                {
                    // Mirror PlayerController.VisitLandscape's real precondition: refuses if still inside a dungeon!
                    if (!allowLandscape || inDungeon) return false;
                    inLandscapeStudy = true;
                    lastVisitedLandscape = target;
                    return true;
                },
                GotoTown: target =>
                {
                    lastGotoTown = target;
                    return new DebugStartTownArrival($"town:{target}", new Vector3(120f, 10f, 240f), 64f);
                },
                SetHour: hour => lastSetHour = hour,
                ApplyWeatherOverride: ch => appliedWeather = ch,
                SyncSavePolicy: () => store.DiagnosticSavesSuppressed = time.ShouldSuppressSaves,
                SetSchematicClutterHidden: hidden => schematicClutterHidden = hidden,
                ClearPlayerInput: () => clearPlayerInputCalls++,
                RestorePlayerCamera: () => playerCamRestores++,
                CurrentOverlayContext: () => new DebugOverlayContext(observer.FocusWorldPos, w => w),
                OnLaunched: _ => onLaunchedCalls++));

        MenuDebugModule debug = new(
            pause: _ => "paused=False",
            title: state => state switch
            {
                "on" => (menu.ReturnToTitle(), menu.Readout()).Item2,
                "off" => (menu.EnterPlay(), menu.Readout()).Item2,
                _ => menu.Readout(),
            },
            listDebugStarts: menu.DescribePresetsJson,
            launchDebugStart: (preset, hour, weather, scale, schematic, ov) =>
            {
                try
                {
                    double? h = string.IsNullOrWhiteSpace(hour) ? null : double.Parse(hour, System.Globalization.CultureInfo.InvariantCulture);
                    double? s = string.IsNullOrWhiteSpace(scale) ? null : double.Parse(scale, System.Globalization.CultureInfo.InvariantCulture);
                    bool? sch = string.IsNullOrWhiteSpace(schematic) ? null : schematic.Equals("on", StringComparison.OrdinalIgnoreCase);
                    IReadOnlyList<string>? ovList = string.IsNullOrWhiteSpace(ov)
                        ? null
                        : ov.Equals("none", StringComparison.OrdinalIgnoreCase)
                            ? []
                            : ov.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    DebugStartPlan plan = menu.ResolveLaunch(preset, new DebugStartLaunchOptions(h, string.IsNullOrWhiteSpace(weather) ? null : weather, s, sch, ovList));
                    return DebugCommandResult.Success(launcher.Execute(plan));
                }
                catch (FormatException ex)
                {
                    return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, ex.Message);
                }
            });

        Check.That(debug.Title("read").Contains("phase=Title", StringComparison.Ordinal), "craft.menu.title read starts on Title");
        Check.That(debug.Title("off").Contains("phase=Playing", StringComparison.Ordinal) && !menu.OnTitle, "craft.menu.title off dismisses Title for CI/live play");
        Check.That(debug.Title("on").Contains("phase=Title", StringComparison.Ordinal) && menu.OnTitle, "craft.menu.title on returns to Title");
        Check.That(debug.ListDebugStarts().Succeeded && debug.ListDebugStarts().Message.Contains(StartupMenu.PortLeeObserverId, StringComparison.Ordinal),
            "debug.start.list returns JSON catalog");

        // 1. Launch Port Lee Observer with heavy-rain + 30x + schematic override through production DebugStartLauncher.
        publishedOverlays.Clear();
        DebugCommandResult launchObs = debug.LaunchDebugStart(StartupMenu.PortLeeObserverId, "", "heavy-rain", "30", "on", "");
        Check.That(launchObs.Succeeded, $"production DebugStartLauncher launches port-lee-observer ({launchObs.Message})");
        Check.That(!menu.OnTitle && onLaunchedCalls == 1, "launching a Debug Start exits Title into Playing and notifies host");
        Check.Equal("Port Lee", lastGotoTown, "GotoTown invoked with Port Lee");
        Check.Equal(6.0, lastSetHour, "preset default dawn hour applied via SetHour");
        Check.Equal(ObserverCameraMode.OverheadTown, observer.Mode, "OverheadTown camera activated");
        Check.That(observer.Schematic && schematicClutterHidden, "schematic override applied to both observer and terrain clutter");
        Check.Equal(30d, time.Scale, "30x fast-forward scale applied");
        Check.Equal(WeatherOverridePreset.HeavyRain, time.WeatherPreset, "heavy-rain override applied");
        Check.That(appliedWeather is { Precipitation: >= 0.75 }, "ApplyWeatherOverride received continuous heavy-rain channels");
        Check.That(time.ShouldSuppressSaves && store.DiagnosticSavesSuppressed, "diagnostic save suppression synced to ProductStore");
        Check.That(overlays.IsEnabled("people.actors") && overlays.IsEnabled("people.anchors"), "preset default overlays enabled");
        Check.Equal(2, publishedOverlays.Count, "enabled overlays published immediately");
        Check.That(clearPlayerInputCalls >= 1 && closeTransientCalls >= 1, "transient surfaces closed and anchored player input cleared");

        // 2. Regression for R11669-1: enter a cave/dungeon, Return to title, then launch a Landscape Study!
        inDungeon = true;
        menu.ReturnToTitle();
        Check.That(menu.OnTitle, "returned to Title while inside a cave/dungeon");
        int leavesBefore = leaveSeparateSpaceCalls;
        DebugCommandResult launchFromCave = debug.LaunchDebugStart(StartupMenu.StudyCanyonId, "", "", "", "", "");
        Check.That(launchFromCave.Succeeded, $"Landscape Study launches cleanly from a cave/dungeon after Return to title ({launchFromCave.Message})");
        Check.Equal(leavesBefore + 1, leaveSeparateSpaceCalls, "production launcher exited the cave/dungeon separate space before VisitLandscape (R11669-1)");
        Check.That(!inDungeon && inLandscapeStudy && lastVisitedLandscape == "canyon", "cave closed and canyon study entered");
        Check.That(!menu.OnTitle, "phase committed to Playing after successful cave -> study launch");
        Check.Equal(ObserverCameraMode.Off, observer.Mode, "first-person preset disables observer camera");
        Check.Equal(1, playerCamRestores, "player camera restored on first-person preset");
        Check.That(!observer.Schematic && !schematicClutterHidden, "schematic clutter restored to false");
        Check.Equal(0, overlays.EnabledCount, "first-person study clears previous overlays");
        Check.Equal(1d, time.Scale, "time scale restored to 1x preset default");

        // 3. Ordinary overworld study launch (not in a dungeon or study): does not call LeaveSeparateSpace redundantly.
        inLandscapeStudy = false;
        inDungeon = false;
        menu.ReturnToTitle();
        int leavesOverworld = leaveSeparateSpaceCalls;
        DebugCommandResult launchOverworld = debug.LaunchDebugStart(StartupMenu.StudyUplandsId, "", "", "", "", "");
        Check.That(launchOverworld.Succeeded && lastVisitedLandscape == "uplands", "overworld Landscape Study launch succeeds");
        Check.Equal(leavesOverworld, leaveSeparateSpaceCalls, "overworld launch does not call LeaveSeparateSpace unnecessarily");

        // 4. Coherent failure check (R11669-1): if VisitLandscape refuses, StartupMenu remains cleanly on Title!
        menu.ReturnToTitle();
        allowLandscape = false;
        int launchedBeforeFail = onLaunchedCalls;
        DebugCommandResult failedStudy = debug.LaunchDebugStart(StartupMenu.StudyTundraId, "", "", "", "", "");
        Check.Equal(DebugCommandStatus.InvalidArguments, failedStudy.Status, "refused VisitLandscape returns failure cleanly");
        Check.That(menu.OnTitle && menu.Phase == StartupPhase.Title, "failed launch keeps StartupMenu coherently on Title (never stranded in Playing)");
        Check.Equal(launchedBeforeFail, onLaunchedCalls, "failed launch does not invoke OnLaunched");

        // 5. Invalid preset returns InvalidArguments cleanly while keeping Title intact.
        allowLandscape = true;
        Check.Equal(DebugCommandStatus.InvalidArguments, debug.LaunchDebugStart("nonexistent", "", "", "", "", "").Status,
            "debug.start.launch rejects unknown preset with InvalidArguments");
        Check.That(menu.OnTitle, "unknown preset leaves StartupMenu on Title");
    });
});

Check.Section("SimulationTickDriver preserves monotonic 60 Hz fixed-tick Step units across pause, 30x fast-forward, explicit step, and return to 1x (#11666 R11666-3)", () =>
{
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        const double FixedDt = 1d / 60d;
        using ProductStore store = new(engine);
        SimulationTimeControl control = new();
        TickTimerProbeModule probe = new(FixedDt);
        double peopleElapsed = 0d;
        SimulationTickDriver driver = new(control, store, [probe], dt => peopleElapsed += dt);

        // 1. Initial 1x frame at host step 1.
        driver.AdvanceFrame(new ProductStep(1, 1U, FixedDt));
        Check.Equal(1L, probe.LastStep, "initial untouched 1x frame starts at host step 1");
        Check.Equal(1L, driver.CurrentSimulationStep, "driver tracks current step 1");
        probe.ArmTimer(durationTicks: 600); // 10 seconds at 60 ticks/s -> fires at step 601.

        // 2. Pause for 120 host frames (host step 2..121): zero simulation updates, timer stays unarmed/unfired.
        Check.That(control.TrySetScale(0d), "scale=0 pauses driver");
        for (long hostStep = 2; hostStep <= 121; hostStep++)
        {
            (int slices, double applied) = driver.AdvanceFrame(new ProductStep(hostStep, 1U, FixedDt));
            Check.That(slices == 0 && applied == 0d, "paused frame emits zero slices");
        }

        Check.Equal(1L, probe.LastStep, "pause freezes ProductStep.Step at 1");
        Check.That(!probe.TimerFired, "10-second timer does not fire while paused");

        // 3. Resume 1x on host step 122: Step advances to 2, NOT jumping forward to host step 122.
        Check.That(control.TrySetScale(1d), "scale=1 resumes from pause");
        driver.AdvanceFrame(new ProductStep(122, 1U, FixedDt));
        Check.Equal(2L, probe.LastStep, "resuming 1x after pause advances Step by +1 (2), without jumping to host step 122");
        Check.That(!probe.TimerFired, "timer still waiting after 2 ticks");

        // 4. 30x fast-forward for 60 frames (host steps 123..182 -> 30.0 s simulated = 1,800 fixed ticks).
        Check.That(control.TrySetScale(30d), "scale=30 enters fast-forward");
        double elapsedBeforeFf = probe.TotalElapsedSeconds;
        for (long hostStep = 123; hostStep <= 182; hostStep++)
            driver.AdvanceFrame(new ProductStep(hostStep, 1U, FixedDt));

        Check.Equal(1_802L, probe.LastStep, "60 frames at 30x/60Hz advance Step by exact 1,800 fixed ticks (2 -> 1802)");
        Check.That(Math.Abs((probe.TotalElapsedSeconds - elapsedBeforeFf) - 30d) < 1e-9,
            "60 frames at 30x/60Hz deliver exact 30.0 s of ElapsedSeconds matching 1,800 ticks");
        Check.That(probe.TimerFired && probe.TimerFiredAtStep >= 601L && probe.TimerFiredAtStep <= 616L,
            $"10-second (600-tick) timer fired at expected simulation step ({probe.TimerFiredAtStep})");

        // 5. Return to 1x on host step 183: Step MUST continue monotonically to 1,803 (never jump backwards to 183!).
        Check.That(control.TrySetScale(1d), "scale=1 resumes from 30x fast-forward");
        driver.AdvanceFrame(new ProductStep(183, 1U, FixedDt));
        Check.Equal(1_803L, probe.LastStep, "resuming 1x after fast-forward advances Step monotonically to 1803 (not backwards to 183)");

        // 6. Explicit debug.time.step 30: advances exact 1,800 fixed ticks (120 x 15-tick 0.25 s slices) and fires 30 s timer.
        probe.ArmTimer(durationTicks: 1_800); // fires at 1803 + 1800 = 3603.
        double elapsedBeforeExplicit = probe.TotalElapsedSeconds;
        (int explicitSlices, double explicitApplied) = driver.StepExplicit(30d);
        Check.Equal(120, explicitSlices, "StepExplicit(30) splits into 120 slices of 15 fixed ticks (0.25 s)");
        Check.That(Math.Abs(explicitApplied - 30d) < 1e-9, "StepExplicit(30) applies exact 30.0 s");
        Check.Equal(3_603L, probe.LastStep, "StepExplicit(30) advances Step by exact 1,800 fixed ticks (1803 -> 3603)");
        Check.That(Math.Abs((probe.TotalElapsedSeconds - elapsedBeforeExplicit) - 30d) < 1e-9,
            "StepExplicit(30) elapsed seconds match tick delta");
        Check.That(probe.TimerFired && probe.TimerFiredAtStep == 3_603L,
            $"30-second (1,800-tick) timer fired on exact target step ({probe.TimerFiredAtStep})");

        // 7. Subsequent 1x frame continues monotonically from 3,603 -> 3,604.
        driver.AdvanceFrame(new ProductStep(184, 1U, FixedDt));
        Check.Equal(3_604L, probe.LastStep, "1x frame after StepExplicit continues monotonically to 3604");

        // 8. Fractional 0.5x over 60 frames advances exact 30 fixed ticks (0.50 s) with zero drift.
        Check.That(control.TrySetScale(0.5d), "scale=0.5 enters slow-motion");
        long stepBeforeSlow = probe.LastStep;
        double elapsedBeforeSlow = probe.TotalElapsedSeconds;
        for (long hostStep = 185; hostStep <= 244; hostStep++)
            driver.AdvanceFrame(new ProductStep(hostStep, 1U, FixedDt));
        Check.Equal(stepBeforeSlow + 30L, probe.LastStep, "60 frames at 0.5x advance exact 30 fixed ticks");
        Check.That(Math.Abs((probe.TotalElapsedSeconds - elapsedBeforeSlow) - 0.5d) < 1e-9,
            "60 frames at 0.5x advance exact 0.50 s elapsed");

        // Global timeline invariants checked across every single slice delivered.
        Check.That(probe.StrictlyMonotonic, "every ProductStep.Step was strictly monotonic (never jumped backwards)");
        Check.That(probe.AllFixedDeltaMatched, "every ProductStep.FixedDeltaSeconds stayed locked to 1/60 s");
        Check.That(probe.AllSlicesBounded, "every slice stayed <= MaxSubStepSeconds (0.25 s)");
        Check.That(Math.Abs(probe.TotalElapsedSeconds - (probe.LastStep * FixedDt)) < 1e-9,
            "cumulative ElapsedSeconds matches Step * FixedDeltaSeconds across the entire session");
        Check.That(Math.Abs(peopleElapsed - probe.TotalElapsedSeconds) < 1e-9,
            "TownPeopleSim received identical elapsed seconds as simulation modules");
    });
});

Check.Section("DebugRoomCatalog blueprints, StartupMenu Debug Rooms integration, and dig-strength parsing (#11275, #11289)", () =>
{
    Check.That(DebugRoomCatalog.All.Count >= 2, "DebugRoomCatalog ships footing-lab and hardness-lab");

    // 1. Footing Lab blueprint (#11275): dry control, flat ice, sloped ice ramp, and wet cave rock lanes.
    DebugRoomBlueprint footing = DebugRoomCatalog.FootingLab.BuildBlueprint();
    Check.Equal(FootingKind.Normal, footing.FootingAt(new Vector3(7.5f, 2.0f, 25f)).Kind, "Lane 1 dry cobblestone reads Normal");
    Check.Equal(FootingKind.Ice, footing.FootingAt(new Vector3(17f, 2.0f, 25f)).Kind, "Lane 2 flat ice sheet reads Ice");
    Check.Equal(FootingKind.Ice, footing.FootingAt(new Vector3(26f, 3.5f, 23f)).Kind, "Lane 3 sloped ice ramp midpoint reads Ice");
    Check.Equal(FootingKind.Ice, footing.FootingAt(new Vector3(26f, 5.0f, 12f)).Kind, "Lane 3 upper ice terrace reads Ice");
    Check.Equal(FootingKind.Wet, footing.FootingAt(new Vector3(35f, 2.0f, 25f)).Kind, "Lane 4 wet cave rock reads Wet");
    Check.That(footing.IceSheets.Count >= 3 && footing.Markers.Count >= 5 && footing.Lights.Count >= 2,
        "Footing Lab declares ice sheets, markers, and lights");

    // 2. Hardness Lab blueprint (#11289): 5 bays covering Soft (1), Timber (2), Stone (3), Ancient masonry + gate (∞), Bedrock (∞).
    DebugRoomBlueprint hardness = DebugRoomCatalog.HardnessLab.BuildBlueprint();
    Check.That(DebugRoomCatalog.HardnessLab.AllowEditing, "Hardness Lab enables ephemeral room editing");
    Check.Equal(MaterialHardness.Soft, hardness.HardnessAt(4, 2, 12, (ushort)hardness.BlockAt(4, 2, 12)).Hardness, "Bay 1 dirt has Soft hardness");
    Check.Equal(MaterialHardness.Timber, hardness.HardnessAt(9, 2, 12, (ushort)hardness.BlockAt(9, 2, 12)).Hardness, "Bay 2 log has Timber hardness");
    Check.Equal(MaterialHardness.Stone, hardness.HardnessAt(14, 2, 12, (ushort)hardness.BlockAt(14, 2, 12)).Hardness, "Bay 3 stone has Stone hardness");
    CellHardness gate = hardness.HardnessAt(20, 3, 12, (ushort)hardness.BlockAt(20, 3, 12));
    Check.That(gate.IsAncientMasonry && float.IsPositiveInfinity(gate.Hardness), "Bay 4 sealed gate shell is unbreakable Ancient masonry");
    CellHardness wall = hardness.HardnessAt(18, 3, 12, (ushort)hardness.BlockAt(18, 3, 12));
    Check.That(wall.IsAncientMasonry && float.IsPositiveInfinity(wall.Hardness), "Bay 4 surround wall is unbreakable Ancient masonry");
    CellHardness breachDirt = hardness.HardnessAt(21, 2, 14, (ushort)hardness.BlockAt(21, 2, 14));
    Check.That(!breachDirt.IsAncientMasonry && breachDirt.Hardness == MaterialHardness.Soft, "Bay 4 breach dirt beside gate stays diggable");
    Check.Equal(MaterialHardness.Unbreakable, hardness.HardnessAt(26, 2, 12, (ushort)hardness.BlockAt(26, 2, 12)).Hardness, "Bay 5 bedrock is unbreakable");

    // 3. StartupMenu & DebugStartLauncher wire DebugRoom presets cleanly and publish menuDebugRoom + footing + lastEditNotice.
    StartupMenu menu = new();
    DebugStartPlan roomPlan = menu.ResolveLaunch(DebugRoomCatalog.HardnessLabId);
    Check.Equal(DebugStartDestinationKind.DebugRoom, roomPlan.Preset.DestinationKind, "hardness-lab targets DebugRoom");
    Check.That(roomPlan.Overlays.SequenceEqual(["debug.rooms"]), "DebugRoom presets enable debug.rooms overlay by default");

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        SimulationTimeControl time = new();
        using ObserverCamera observer = new(engine, w => w);
        DebugOverlayHost overlays = new(_ => { });
        overlays.Register(new DelegateDebugOverlayLayer("debug.rooms", "Debug Rooms", "Room labels", (_, _) => { }));
        string? enteredRoom = null;
        bool allowEnter = true;
        DebugStartLauncher launcher = new(
            menu, time, observer, overlays,
            new DebugStartHostHooks(
                CloseTransientSurfaces: () => { },
                IsInSeparateSpace: () => enteredRoom is not null,
                LeaveSeparateSpace: () => enteredRoom = null,
                VisitLandscape: _ => false,
                GotoTown: _ => null,
                SetHour: _ => { },
                ApplyWeatherOverride: _ => { },
                SyncSavePolicy: () => { },
                SetSchematicClutterHidden: _ => { },
                ClearPlayerInput: () => { },
                RestorePlayerCamera: () => { },
                CurrentOverlayContext: () => new DebugOverlayContext(Vector3.Zero, w => w),
                OnLaunched: _ => { },
                EnterDebugRoom: id =>
                {
                    if (!allowEnter) return false;
                    enteredRoom = id;
                    return true;
                }));

        string launched = launcher.Execute(roomPlan);
        Check.Equal(DebugRoomCatalog.HardnessLabId, enteredRoom, "DebugStartLauncher invokes EnterDebugRoom");
        Check.That(launched.Contains("dest=room:hardness-lab", StringComparison.Ordinal), $"launch summary records room destination ({launched})");
        Check.That(overlays.IsEnabled("debug.rooms"), "debug.rooms overlay enabled on room launch");
        Check.That(!menu.OnTitle, "menu enters Playing after DebugRoom launch");

        // Coherent failure check when EnterDebugRoom refuses.
        menu.ReturnToTitle();
        allowEnter = false;
        Check.Throws<FormatException>(() => launcher.Execute(menu.ResolveLaunch(DebugRoomCatalog.FootingLabId)), "refused EnterDebugRoom throws FormatException");
        Check.That(menu.OnTitle, "refused DebugRoom launch leaves menu coherently on Title");

        // ProductUiProjection publishes menuDebugRoom, footing, lastEditNotice, editNoticeSeq, and debugRoom.
        UiValue projected = ProductUiProjection.Create(
            sceneFacts: null,
            player: new PlayerUiFacts(1, 2, 3, 0, 0, true, false)
            {
                Footing = "ice(debug-ice)",
                LastEditNotice = "Ancient tower gate does not yield to your tool.",
                EditNoticeSequence = 2,
                DebugRoom = DebugRoomCatalog.HardnessLabId,
            },
            discovery: null, actions: null, conditions: null, survival: null, inventory: null, dungeon: null,
            menu: new GameMenuUiFacts(Paused: true, QuitAvailable: false, OnTitle: false, HasWorld: true,
                DebugStartsJson: menu.DescribePresetsJson(), OverlayLayersJson: overlays.DescribeJson(), ActiveDebugRoom: DebugRoomCatalog.HardnessLabId));
        Dictionary<string, string> strFields = [];
        Dictionary<string, double> numFields = [];
        ReadOnlySpan<StructuredValueNode> nodes = projected.Nodes.Span;
        ReadOnlySpan<byte> utf8 = projected.Utf8.Span;
        for (int i = 1; i < nodes.Length; i++)
        {
            StructuredValueNode node = nodes[i];
            string key = Encoding.UTF8.GetString(utf8.Slice((int)node.KeyOffset, (int)node.KeyLen));
            if (node.Kind == StructuredValueKind.String)
                strFields[key] = Encoding.UTF8.GetString(utf8.Slice((int)node.TextOffset, (int)node.TextLen));
            else if (node.Kind == StructuredValueKind.Number)
                numFields[key] = node.NumberValue;
        }
        Check.Equal(DebugRoomCatalog.HardnessLabId, strFields["menuDebugRoom"], "menuDebugRoom projected for Pause Menu");
        Check.Equal("ice(debug-ice)", strFields["footing"], "footing projected");
        Check.Equal("Ancient tower gate does not yield to your tool.", strFields["lastEditNotice"], "lastEditNotice projected");
        Check.Equal(2d, numFields["editNoticeSeq"], "editNoticeSeq projected");
        Check.Equal(DebugRoomCatalog.HardnessLabId, strFields["debugRoom"], "debugRoom projected");
    });

    // Dig strength parser check.
    Check.That(DebugRoomDebugModule.TryParseDigStrength("soft", out float s1, out _) && s1 == TerrainEditStrength.SoftTool, "soft -> 1.5");
    Check.That(DebugRoomDebugModule.TryParseDigStrength("timber", out float s2, out _) && s2 == TerrainEditStrength.TimberTool, "timber -> 2.5");
    Check.That(DebugRoomDebugModule.TryParseDigStrength("pick", out float s3, out _) && s3 == TerrainEditStrength.DefaultDig, "pick -> 3.5");
    Check.That(DebugRoomDebugModule.TryParseDigStrength("10", out float s4, out _) && s4 == 10f, "custom numeric strength parses");
    Check.That(!DebugRoomDebugModule.TryParseDigStrength("-1", out _, out _) && !DebugRoomDebugModule.TryParseDigStrength("bogus", out _, out _), "invalid strengths rejected");
});

Check.Section("Guideline physics, mist-sump crossing, fade-ribbon gnaw/sever/secure, and line-lab room (#10173)", () =>
{
    // 1. line-lab is registered in DebugRoomCatalog and surfaced automatically in StartupMenu debug starts.
    Check.That(DebugRoomCatalog.Find(DebugRoomCatalog.LineLabId) == DebugRoomCatalog.LineLab, "line-lab registered in DebugRoomCatalog");
    StartupMenu menu = new();
    DebugStartPlan lineLabPlan = menu.ResolveLaunch(DebugRoomCatalog.LineLabId);
    Check.Equal(DebugStartDestinationKind.DebugRoom, lineLabPlan.Preset.DestinationKind,
        "line-lab auto-surfaced in StartupMenu debug starts");

    DebugRoomBlueprint lab = DebugRoomCatalog.LineLab.BuildBlueprint();
    Check.That(lab.MistRegions.Count == 1, "line-lab declares one stirrable volumetric mist sump region");
    Check.That(lab.CreatureSpawns.Count == 2 && lab.CreatureSpawns.All(s => s.KindId == "fade-ribbon"),
        "line-lab spawns two fade-ribbons inside the mist sump");
    Check.That(!lab.InMist(lab.SpawnFeet + Vector3.UnitY), "line-lab Near Safe Bank spawn lies outside mist");
    Check.That(!lab.InMist(new Vector3(24f, 3.0f, 10f)), "line-lab Far Safe Bank lies outside mist");
    Check.That(lab.InMist(new Vector3(24f, 3.0f, 31f)), "line-lab mist sump centre lies inside mist");
    foreach (DebugRoomCreatureSpawn spawn in lab.CreatureSpawns)
        Check.That(lab.InMist(spawn.Feet + Vector3.UnitY), $"line-lab spawn {spawn.KindId} at {spawn.Feet} sits inside mist");

    // 2. Laying line from Near Safe Bank into mist, testing Verlet catenary sag, gnaw/tug/fray, and severing.
    GuidelineSimulation sim = new();
    Vector3 nearFeet = new(24f, 2f, 50f);
    Check.Equal(GuidelineEvent.Anchored, sim.ToggleAt(nearFeet, playerInMist: false), "first L anchors a fresh guideline");
    Check.Equal(GuidelineStatus.Laying, sim.Status, "guideline enters Laying status");
    Check.That(!sim.IsAttackable, "guideline on dry Near Safe Bank is not yet attackable");

    // Walk 22 m straight into the mist sump (z = 50 -> 28), stepping Verlet physics at 60 Hz.
    Vector3 walkFeet = nearFeet;
    for (int stepIdx = 0; stepIdx < 180; stepIdx++)
    {
        walkFeet = new Vector3(24f, 2f, 50f - (22f * ((stepIdx + 1) / 180f)));
        bool inMist = lab.InMist(walkFeet + Vector3.UnitY);
        sim.Step(1d / 60d, walkFeet, inMist, p => lab.InMist(p));
    }
    Check.Equal(GuidelineStatus.Laying, sim.Status, "guideline stays Laying inside mist");
    Check.That(sim.TotalLengthMetres >= 20f && sim.MistLengthMetres >= 15f,
        $"laid line tracks total and mist exposure (total={sim.TotalLengthMetres:F1}m, mist={sim.MistLengthMetres:F1}m)");
    Check.That(sim.IsAttackable, "guideline with exposed mist nodes is attackable by fade-ribbons");

    // Verify natural Verlet catenary sag on free nodes between pinned pitons (below anchor height, above floor).
    GuidelineNode? saggedFreeNode = sim.Nodes.FirstOrDefault(n => !n.Pinned && n.InMist);
    Check.That(saggedFreeNode is not null
        && saggedFreeNode.Position.Y < 2f + GuidelineConstants.AnchorHeightMetres - 0.02f
        && saggedFreeNode.Position.Y >= 2f + GuidelineConstants.FloorClearanceMetres - 1e-3f,
        $"free rope node sags naturally under gravity above floor (y={saggedFreeNode?.Position.Y:F3})");

    // Fade-ribbon selects an exposed mist target and gnaws it: rhythmic tug waves deflect the rope and reduce integrity slowly.
    GuidelineAttackTarget? target = sim.SelectTargetFor(new Vector3(33f, 2f, 35f));
    Check.That(target is GuidelineAttackTarget && sim.Nodes[target.Value.NodeIndex].InMist, "fade-ribbon targets an exposed mist node");
    int tugs = 0;
    for (int i = 0; i < 180; i++) // 3 seconds of continuous gnawing
    {
        GuidelineEvent gEv = sim.ApplyGnaw(attackerId: 42, target!.Value.NodeIndex, 1f / 60f);
        if (gEv.HasFlag(GuidelineEvent.Tugged)) tugs++;
        sim.Step(1d / 60d, walkFeet, true, p => lab.InMist(p));
    }
    Check.That(tugs >= 3 && sim.UnderAttack && sim.Integrity < 90f && sim.Integrity > 75f,
        $"3 s of gnawing triggers rhythmic tugs and slow damage (tugs={tugs}, integrity={sim.Integrity:F1})");
    Check.That(sim.Nodes[target!.Value.NodeIndex].Fray > 0.2f && sim.MaxTugDeflectionMetres > 0.05f,
        $"gnawing visibly frays and deflects rope (fray={sim.Nodes[target.Value.NodeIndex].Fray:F2}, deflect={sim.MaxTugDeflectionMetres:F3}m)");
    Check.That(sim.HudSummary(walkFeet).Contains("UNDER ATTACK", StringComparison.Ordinal),
        $"HUD warns player during attack ('{sim.HudSummary(walkFeet)}')");

    // Continuing uninterrupted gnawing eventually severs the line (~18 more seconds) and destroys the mist route.
    bool severed = false;
    for (int i = 0; i < 1500 && !severed; i++)
    {
        GuidelineEvent gEv = sim.ApplyGnaw(attackerId: 42, target.Value.NodeIndex, 1f / 60f);
        if (gEv.HasFlag(GuidelineEvent.Severed)) severed = true;
        sim.Step(1d / 60d, walkFeet, true, p => lab.InMist(p));
    }
    Check.That(severed && sim.Status == GuidelineStatus.Severed && !sim.IsAttackable && sim.SelectTargetFor(new Vector3(33f, 2f, 35f)) is null,
        "sustained gnawing severs the line cleanly and stops further attacks");
    // Step 1 s after sever so broken tail falls onto the floor, and verify the mist span between dry stub and tail is lost.
    for (int i = 0; i < 60; i++)
        sim.Step(1d / 60d, walkFeet, true, p => lab.InMist(p));
    float cutTailY = sim.Nodes[sim.SeverSplitIndex + 1].Position.Y;
    float cutGapMetres = Vector3.Distance(sim.Nodes[sim.SeverSplitIndex].Position, sim.Nodes[sim.SeverSplitIndex + 1].Position);
    Check.That(cutTailY < 2f + 0.30f, $"severed tail drops limp toward cave floor (y={cutTailY:F3})");
    Check.That(cutGapMetres > 5.0f && !sim.Nodes[sim.SeverSplitIndex].InMist,
        $"sever destroys the mist route leaving a wide lost gap from dry stub to limp tail (gap={cutGapMetres:F2}m)");

    // 2b. R10173-1 & R10173-3: Cut cannot be bypassed in mist OR by pressing L on the far bank; recovery requires returning to the starting bank.
    // (Engine-backed 3D walkability over drops, 26-degree ridges, solid ribs, and low-mist jumps is proven directly in tests/PlayerBody.)
    static GuidelineBankRelation LineLabClassify(Vector3 a, Vector3 b)
    {
        if (MathF.Abs(a.Y - 2f) > 0.45f || (a.Z >= 16f && a.Z <= 46f))
            return GuidelineBankRelation.NoDryGround;
        if ((a.Z > 46f && b.Z > 46f) || (a.Z < 16f && b.Z < 16f))
            return GuidelineBankRelation.StartingBank;
        return GuidelineBankRelation.FarBank;
    }

    GuidelineSimulation cutRepro = new();
    Vector3 anchor54 = new(24f, 2f, 54f);
    Check.Equal(GuidelineEvent.AnchorBlocked, cutRepro.ToggleAt(new Vector3(24f, 2f, 38f), playerInMist: true, LineLabClassify),
        "pressing L while Inactive inside mist refuses to plant a piton in mist");
    Check.Equal(GuidelineStatus.Inactive, cutRepro.Status, "refused mist anchor leaves line Inactive");
    Check.Equal(GuidelineEvent.Anchored, cutRepro.ToggleAt(anchor54, playerInMist: false, LineLabClassify),
        "normal L control anchors on dry Near Safe Bank at (24,2,54)");
    Vector3 originalAnchor = cutRepro.StartAnchor!.Value;
    for (int stepIdx = 0; stepIdx < 120; stepIdx++)
    {
        Vector3 p = new(24f, 2f, 54f - (16f * ((stepIdx + 1) / 120f))); // (24,2,54) -> (24,2,38)
        cutRepro.Step(1d / 60d, p, lab.InMist(p + Vector3.UnitY), pt => lab.InMist(pt), null, LineLabClassify);
    }
    Vector3 cutSpot = new(24f, 2f, 38f);
    Check.Equal(GuidelineEvent.Severed, cutRepro.SeverAt(cutRepro.Nodes.Count / 2), "midway cut severs the laid line");
    int severedNodeCount = cutRepro.Nodes.Count;
    for (int i = 0; i < 60; i++)
        cutRepro.Step(1d / 60d, cutSpot, true, pt => lab.InMist(pt), null, LineLabClassify);
    float cutReproGap = Vector3.Distance(cutRepro.Nodes[cutRepro.SeverSplitIndex].Position, cutRepro.Nodes[cutRepro.SeverSplitIndex + 1].Position);
    Check.That(cutReproGap > 5.0f, $"midway cut at (24,2,38) wipes out the mist route instead of leaving a ~0.9m gap (gap={cutReproGap:F2}m)");
    Check.Equal(GuidelineEvent.AnchorBlocked, cutRepro.ToggleAt(cutSpot, playerInMist: true, LineLabClassify),
        "pressing L at (24,2,38) inside mist after a cut is blocked and cannot plant a replacement piton");
    Check.Equal(GuidelineStatus.Severed, cutRepro.Status, "line remains Severed after blocked L press in mist");
    Check.That(cutRepro.Integrity <= 0f, "integrity remains 0 after blocked L press in mist");
    // Walking straight from (24,2,38) to the Far Safe Bank (24,2,10) AND pressing L there must STILL preserve Severed + original anchor!
    for (int stepIdx = 0; stepIdx < 180; stepIdx++)
    {
        Vector3 p = new(24f, 2f, 38f - (28f * ((stepIdx + 1) / 180f))); // (24,2,38) -> (24,2,10)
        cutRepro.Step(1d / 60d, p, lab.InMist(p + Vector3.UnitY), pt => lab.InMist(pt), null, LineLabClassify);
    }
    Vector3 farSpot = new(24f, 2f, 10f);
    Check.Equal(GuidelineStatus.Severed, cutRepro.Status, "continuing straight to Far Safe Bank after a cut never secures the severed line");
    Check.Equal(GuidelineEvent.AnchorBlocked, cutRepro.ToggleAt(farSpot, playerInMist: false, LineLabClassify),
        "R10173-3: pressing L on the Far Safe Bank (24,2,10) after a sever is blocked and cannot recover without returning");
    Check.Equal(GuidelineStatus.Severed, cutRepro.Status, "pressing L on Far Safe Bank preserves Severed status");
    Check.That(cutRepro.Integrity <= 0f && cutRepro.StartAnchor == originalAnchor && cutRepro.Nodes.Count == severedNodeCount,
        "pressing L on Far Safe Bank preserves 0 integrity, original start anchor, and original stub");
    // Retreating back to the starting Near Safe Bank lets normal L control recover, restore full integrity, and cross to secure.
    Vector3 retreatDry = new(24f, 2f, 52f);
    Check.Equal(GuidelineEvent.Anchored, cutRepro.ToggleAt(retreatDry, playerInMist: false, LineLabClassify),
        "retreating to starting Near Safe Bank allows normal L control to re-anchor a fresh line");
    Check.Equal(GuidelineStatus.Laying, cutRepro.Status, "re-anchored line on starting bank enters Laying");
    Check.That(cutRepro.Integrity >= GuidelineConstants.MaximumIntegrity - 1e-3f, "re-anchoring on starting bank restores full integrity");
    for (int stepIdx = 0; stepIdx < 300; stepIdx++)
    {
        Vector3 p = new(24f, 2f, 52f - (42f * ((stepIdx + 1) / 300f))); // cross to Far Safe Bank (24,2,10)
        cutRepro.Step(1d / 60d, p, lab.InMist(p + Vector3.UnitY), pt => lab.InMist(pt), null, LineLabClassify);
    }
    Check.Equal(GuidelineStatus.Secured, cutRepro.Status, "fresh line re-anchored after retreat secures upon reaching Far Safe Bank");

    // 3a. R10173-2: Lateral retreat back onto the starting Near Safe Bank stays Laying & vulnerable, then crossing to Far Safe Bank secures.
    GuidelineSimulation retreat = new();
    Check.Equal(GuidelineEvent.Anchored, retreat.ToggleAt(anchor54, playerInMist: false, LineLabClassify),
        "anchor for lateral retreat route at (24,2,54)");
    for (int stepIdx = 0; stepIdx < 120; stepIdx++)
    {
        Vector3 p = new(24f, 2f, 54f - (16f * ((stepIdx + 1) / 120f)));
        retreat.Step(1d / 60d, p, lab.InMist(p + Vector3.UnitY), pt => lab.InMist(pt), null, LineLabClassify);
    }
    for (int stepIdx = 0; stepIdx < 90; stepIdx++)
    {
        Vector3 p = new(24f + (11f * ((stepIdx + 1) / 90f)), 2f, 38f);
        retreat.Step(1d / 60d, p, lab.InMist(p + Vector3.UnitY), pt => lab.InMist(pt), null, LineLabClassify);
    }
    for (int stepIdx = 0; stepIdx < 180; stepIdx++)
    {
        Vector3 p = new(35f, 2f, 38f + (18f * ((stepIdx + 1) / 180f)));
        GuidelineEvent ev = retreat.Step(1d / 60d, p, lab.InMist(p + Vector3.UnitY), pt => lab.InMist(pt), null, LineLabClassify);
        Check.That(!ev.HasFlag(GuidelineEvent.Secured), $"lateral retreat step at (35,2,{p.Z:F2}) must not emit Secured");
    }
    Check.Equal(GuidelineStatus.Laying, retreat.Status,
        "retreating sideways onto the starting Near Safe Bank keeps the guideline Laying");
    Check.That(retreat.IsAttackable && retreat.SelectTargetFor(new Vector3(33f, 2f, 38f)) is not null,
        "retreated guideline remains vulnerable to fade-ribbon attacks");
    GuidelineEvent nearBankL = retreat.ToggleAt(new Vector3(35f, 2f, 46.04f), playerInMist: false, LineLabClassify);
    Check.That(nearBankL != GuidelineEvent.Secured && retreat.Status == GuidelineStatus.Laying,
        $"pressing L at (35,2,46.04) on the starting bank must not secure the line (event={nearBankL}, status={retreat.Status})");
    // NoDryGround (e.g. airborne jump) must also never trigger Secured.
    GuidelineEvent airStep = retreat.Step(1d / 60d, new Vector3(24f, 2.7f, 30f), false, pt => lab.InMist(pt), null, LineLabClassify);
    Check.That(!airStep.HasFlag(GuidelineEvent.Secured) && retreat.Status == GuidelineStatus.Laying,
        "R10173-5: NoDryGround classification never triggers Secured");
    bool securedAfterRetreat = false;
    for (int stepIdx = 0; stepIdx < 320; stepIdx++)
    {
        Vector3 p = new(35f, 2f, 54f - (44f * ((stepIdx + 1) / 320f)));
        GuidelineEvent ev = retreat.Step(1d / 60d, p, lab.InMist(p + Vector3.UnitY), pt => lab.InMist(pt), null, LineLabClassify);
        if (ev.HasFlag(GuidelineEvent.Secured)) securedAfterRetreat = true;
    }
    Check.That(securedAfterRetreat && retreat.Status == GuidelineStatus.Secured && !retreat.IsAttackable,
        "crossing to the opposite mouth (Far Safe Bank) auto-secures the line");

    // 3b. Direct crossing from Near Safe Bank across the mist sump to Far Safe Bank auto-secures the line.
    GuidelineSimulation crossing = new();
    Check.That(crossing.StartAt(nearFeet, playerInMist: false), "direct crossing anchors on dry Near Safe Bank");
    bool securedEvent = false;
    for (int stepIdx = 0; stepIdx < 300; stepIdx++)
    {
        Vector3 p = new(24f, 2f, 50f - (40f * ((stepIdx + 1) / 300f))); // z = 50 -> 10 (Far Safe Bank)
        bool inMist = lab.InMist(p + Vector3.UnitY);
        GuidelineEvent ev = crossing.Step(1d / 60d, p, inMist, pt => lab.InMist(pt), null, LineLabClassify);
        if (ev.HasFlag(GuidelineEvent.Secured)) securedEvent = true;
    }
    Check.That(securedEvent && crossing.Status == GuidelineStatus.Secured && !crossing.IsAttackable
        && crossing.SelectTargetFor(new Vector3(24f, 2f, 31f)) is null,
        "reaching the Far Safe Bank auto-secures the guideline so fade-ribbons no longer attack it");

    // 4. ProductUiProjection publishes the guideline HUD field cleanly.
    UiValue projected = ProductUiProjection.Create(
        sceneFacts: null,
        player: new PlayerUiFacts(24d, 3.55d, 30d, 0d, 0d, true, false)
        {
            DebugRoom = DebugRoomCatalog.LineLabId,
            Guideline = "UNDER ATTACK 22.0m · 82% · 9m away!",
        },
        discovery: null, actions: null, conditions: null, survival: null, inventory: null, dungeon: null);
    string? projectedLine = null;
    ReadOnlySpan<StructuredValueNode> pNodes = projected.Nodes.Span;
    ReadOnlySpan<byte> pUtf8 = projected.Utf8.Span;
    for (int i = 1; i < pNodes.Length; i++)
    {
        if (pNodes[i].Kind == StructuredValueKind.String
            && Encoding.UTF8.GetString(pUtf8.Slice((int)pNodes[i].KeyOffset, (int)pNodes[i].KeyLen)) == "guideline")
            projectedLine = Encoding.UTF8.GetString(pUtf8.Slice((int)pNodes[i].TextOffset, (int)pNodes[i].TextLen));
    }
    Check.Equal("UNDER ATTACK 22.0m · 82% · 9m away!", projectedLine, "ProductUiProjection publishes guideline HUD cue");
});

Check.Section("combat-lab blueprint, buttons, passive wanderer defaults, melee swing machine, and HUD projection", () =>
{
    // 1. combat-lab is registered in DebugRoomCatalog with non-editable sunlit courtyard, 7 buttons, passive wander area, and 4 default spawns.
    DebugRoomSpec? spec = DebugRoomCatalog.Find(DebugRoomCatalog.CombatLabId);
    Check.That(spec is not null && !spec.AllowEditing, "combat-lab is registered as a non-editable debug room");
    DebugRoomBlueprint arena = spec!.BuildBlueprint();
    Check.Equal(7, arena.Buttons.Count, "combat-lab places 7 tactile E-to-press console buttons");
    Check.That(arena.Buttons.Any(b => b.Id == "respawn-pack" && b.Action == "respawn-pack"), "combat-lab includes respawn-pack button");
    Check.That(arena.Buttons.Any(b => b.Id == "toggle-aggro" && b.Action == "toggle-aggro"), "combat-lab includes toggle-aggro button");
    Check.That(arena.Buttons.Any(b => b.Id == "spawn-gaunt" && b.Action == "spawn:gaunt"), "combat-lab includes individual enemy spawn button");
    Check.That(arena.Buttons.Any(b => b.Id == "clear-all" && b.Action == "clear-all"), "combat-lab includes clear-all button");
    Check.That(arena.WanderArea is { PassiveByDefault: true }, "combat-lab enemies ignore the player by default in passive wander area");
    Check.Equal(4, arena.CreatureSpawns.Count, "combat-lab starts with a mixed 4-enemy target pack");
    Check.That(arena.SpawnFeet.Z > arena.Buttons[0].Position.Z, "player spawns on the console deck facing the buttons and arena gallery");

    // 2. WeaponCatalog & MeleeSwingMachine cadence (Idle -> Windup -> Active -> Recovery -> Idle) + hit deduplication.
    Check.Equal(4, WeaponCatalog.All.Count, "WeaponCatalog defines blade, hatchet, spear, and fists");
    MeleeSwingMachine machine = new();
    Check.Equal(WeaponCatalog.BladeId, machine.Equipped.Id, "MeleeSwingMachine defaults to Frontier Blade");
    Check.That(machine.Select(WeaponCatalog.SpearId) && machine.Equipped.Id == WeaponCatalog.SpearId, "Select switches equipped weapon when idle");
    Check.That(machine.BeginSwing() && machine.Busy && machine.Phase == MeleeSwingPhase.Windup, "BeginSwing enters Windup phase");
    Check.That(!machine.Select(WeaponCatalog.HatchetId), "Cannot switch weapons mid-swing");

    bool sawActive = false, sawRecovery = false;
    int activeFrames = 0;
    for (int i = 0; i < 120 && machine.Busy; i++)
    {
        bool active = machine.Step(1f / 60f);
        if (active) { sawActive = true; activeFrames++; }
        if (machine.Phase == MeleeSwingPhase.Recovery) sawRecovery = true;
    }
    Check.That(sawActive && activeFrames >= 3 && sawRecovery && !machine.Busy && machine.Phase == MeleeSwingPhase.Idle,
        $"swing completes Windup -> Active ({activeFrames} frames) -> Recovery -> Idle cleanly");
    Check.Equal(1, machine.SwingCount, "SwingCount increments once per completed swing");

    // 3. PlayerInputState reports PrimaryClickRequested independently of terrain edits.
    PlayerInputState input = new();
    ProductInputEvent[] clickEvents =
    [
        default(ProductInputEvent) with { Kind = InputEventKind.PointerButton, Edge = InputEdge.Pressed, PointerButton = PointerButton.Primary },
    ];
    PlayerInputFrame clickFrame = input.Consume(clickEvents, 1f / 60f);
    Check.That(clickFrame.PrimaryClickRequested, "Primary mouse click sets PrimaryClickRequested");
    PlayerInputFrame nextFrame = input.Consume([], 1f / 60f);
    Check.That(!nextFrame.PrimaryClickRequested, "PrimaryClickRequested is one-shot and clears on the next frame");

    // 4. ProductUiProjection publishes the combat HUD field cleanly.
    UiValue projected = ProductUiProjection.Create(
        sceneFacts: null,
        player: new PlayerUiFacts(17d, 3.55d, 36.2d, 0d, -8d, true, false)
        {
            DebugRoom = DebugRoomCatalog.CombatLabId,
            Combat = "Frontier Blade [1-4/LMB/J] · AI: PASSIVE (ignore) · targets 4",
        },
        discovery: null, actions: null, conditions: null, survival: null, inventory: null, dungeon: null);
    string? projectedCombat = null;
    ReadOnlySpan<StructuredValueNode> cNodes = projected.Nodes.Span;
    ReadOnlySpan<byte> cUtf8 = projected.Utf8.Span;
    for (int i = 1; i < cNodes.Length; i++)
    {
        if (cNodes[i].Kind == StructuredValueKind.String
            && Encoding.UTF8.GetString(cUtf8.Slice((int)cNodes[i].KeyOffset, (int)cNodes[i].KeyLen)) == "combat")
            projectedCombat = Encoding.UTF8.GetString(cUtf8.Slice((int)cNodes[i].TextOffset, (int)cNodes[i].TextLen));
    }
    Check.Equal("Frontier Blade [1-4/LMB/J] · AI: PASSIVE (ignore) · targets 4", projectedCombat, "ProductUiProjection publishes combat HUD row");
});

Check.Section("PlayerStatusEffects and structured ProductUiProjection sub-trees (#11091, #11785)", () =>
{
    PlayerUiFacts afflicted = new(0, 1.7, 0, 0, 0, true, false)
    {
        SporeMarkSeconds = 12.5,
        SporeMarkShare = 0.5,
        Seized = true,
        SeizedStruggle = 0.4,
        NumbSeconds = 6.0,
        Footing = "Ice",
    };
    SurvivalUiFacts exposed = new(Satiety: 10, Breath: 10, MaximumBreath: 10, LastHarm: "", Wetness: 45, Chill: 70, Weather: "Storm", Sheltered: false);
    DungeonUiFacts darkLantern = new("inside", 1, "", false, false, "", LanternPhase: "Out");
    InventoryUiFacts pack = new("Torch", "0|torch|Torch|3|light;2|rations|Rations|1|food", "", 4, 20, 3, "")
    {
        HotbarSlots = 4,
        PackSlots = 8,
        Selected = 0,
    };

    IReadOnlyList<PlayerStatusEffect> collected = PlayerStatusEffects.Collect(afflicted, exposed, darkLantern);
    HashSet<string> ids = [.. collected.Select(s => s.Id)];
    Check.That(ids.Contains("seized") && ids.Contains("numbed") && ids.Contains("spore-mark")
        && ids.Contains("lantern-dark") && ids.Contains("chill") && ids.Contains("wet")
        && ids.Contains("hunger") && ids.Contains("footing"),
        "PlayerStatusEffects collects every active ruin hazard, lantern drain, survival, and footing condition");

    UiValue projected = ProductUiProjection.Create(
        sceneFacts: null,
        player: afflicted,
        discovery: null,
        actions: null,
        conditions: null,
        survival: exposed,
        inventory: pack,
        dungeon: darkLantern,
        uiScale: 1.25);

    ReadOnlySpan<StructuredValueNode> nodes = projected.Nodes.Span;
    ReadOnlySpan<byte> utf8 = projected.Utf8.Span;
    bool hasStatusesArray = false;
    bool hasHotbarArray = false;
    bool hasScaleRange = false;
    double? projectedScale = null;
    for (int i = 0; i < nodes.Length; i++)
    {
        StructuredValueNode node = nodes[i];
        if (node.KeyLen == 0) continue;
        string key = System.Text.Encoding.UTF8.GetString(utf8.Slice((int)node.KeyOffset, (int)node.KeyLen));
        if (key == "statuses" && node.Kind == StructuredValueKind.Array && node.ChildCount == (uint)collected.Count)
            hasStatusesArray = true;
        else if (key == "hotbarEntries" && node.Kind == StructuredValueKind.Array && node.ChildCount == 4)
            hasHotbarArray = true;
        else if (key == "uiScaleRange" && node.Kind == StructuredValueKind.Object && node.ChildCount == 3)
            hasScaleRange = true;
        else if (key == "uiScale" && node.Kind == StructuredValueKind.Number)
            projectedScale = node.NumberValue;
    }

    Check.That(hasStatusesArray, "ProductUiProjection emits structured statuses[] array matching PlayerStatusEffects");
    Check.That(hasHotbarArray, "ProductUiProjection emits structured hotbarEntries[] array matching hotbar slot count");
    Check.That(hasScaleRange, "ProductUiProjection emits structured uiScaleRange object");
    Check.Equal(1.25d, projectedScale ?? 0d, "ProductUiProjection emits explicit uiScale number");
});

return Check.Finish("Observation");

/// <summary>Tick-based timer &amp; elapsed-time probe verifying fixed-tick ProductStep invariants (#11666 R11666-3).</summary>
sealed class TickTimerProbeModule(double expectedFixedDt) : IProductModule
{
    public long LastStep { get; private set; }
    public double TotalElapsedSeconds { get; private set; }
    public bool StrictlyMonotonic { get; private set; } = true;
    public bool AllFixedDeltaMatched { get; private set; } = true;
    public bool AllSlicesBounded { get; private set; } = true;
    public bool TimerFired { get; private set; }
    public long TimerFiredAtStep { get; private set; } = -1;

    private long timerTargetStep = long.MaxValue;

    public void ArmTimer(long durationTicks)
    {
        TimerFired = false;
        TimerFiredAtStep = -1;
        timerTargetStep = LastStep + durationTicks;
    }

    public void Start() { }
    public void Restart() { }
    public void Dispose() { }

    public void Update(ProductStep step)
    {
        if (step.Step <= LastStep) StrictlyMonotonic = false;
        if (Math.Abs(step.FixedDeltaSeconds - expectedFixedDt) > 1e-12) AllFixedDeltaMatched = false;
        if (step.ElapsedSeconds > SimulationTimeControl.MaxSubStepSeconds + 1e-9) AllSlicesBounded = false;
        LastStep = step.Step;
        TotalElapsedSeconds += step.ElapsedSeconds;
        if (!TimerFired && step.Step >= timerTargetStep)
        {
            TimerFired = true;
            TimerFiredAtStep = step.Step;
        }
    }
}
