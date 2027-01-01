using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Quests;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using Rusty.Engine.Entities;
using Rusty.Engine.FirstPerson;
using Rusty.Engine.Testing;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Developing;
using RustyWorlds.Handling;
using RustyWorlds.Holding;
using RustyWorlds.Moving;
using RustyWorlds.Noticing;
using RustyWorlds.Places;
using RustyWorlds.Playing;
using RustyWorlds.Questing;
using RustyWorlds.Roads;
using RustyWorlds.Walking;
using WorldsMenuDebugModule = RustyWorlds.Developing.MenuDebugModule;

if (args.Contains("--dump-ui-snapshot"))
{
    Console.WriteLine(UiValueJson.Encode(BuildRepresentativeProjection()));
    return 0;
}

Check.Section("RustyWorlds.Developing.Overlays registers layers, costs zero work when off, and clears cleanly (#11665, #13098)", () =>
{
    List<OverlaySetRequest> published = [];
    List<OverlaySetShowRequest> shown = [];
    Overlays host = new(published.Add, shown.Add);

    int peopleCollects = 0;
    int peopleOffs = 0;
    int creaturesCollects = 0;
    TestOverlay peopleLayer = new(
        "people.actors",
        "Town resident beacons & routes",
        on =>
        {
            peopleCollects++;
            on.Mark(Vector3.Zero, 0.35f, new Color(0.2f, 0.9f, 0.4f, 1f), true);
        },
        () => peopleOffs++);
    TestOverlay creaturesLayer = new(
        "creatures.labels",
        "Awake creature \"status\" labels",
        on =>
        {
            creaturesCollects++;
            OverlayItem label = OverlayItem.Label(new OverlayPlace(OverlaySpace.World, 0, 0), Vector3.UnitY, "mole idle", new Color(1f, 0.9f, 0.3f, 1f), true);
            on.Add(in label);
        });

    host.Are([peopleLayer, creaturesLayer]);
    Check.Equal(2, host.Here.Count, "both layers register cleanly on shared Overlays");
    Check.Equal(0, host.On.Count(), "newly registered layers default to off");

    // Disabled layers incur zero Draw calls and zero Engine PublishOverlaySet calls.
    host.Draw("overworld", new Vector3(10f, 5f, 20f), steps: 1, fromWithin: true);
    Check.Equal(0, peopleCollects, "off people layer must not be drawn");
    Check.Equal(0, creaturesCollects, "off creatures layer must not be drawn");
    Check.Equal(0, published.Count, "Draw with zero on layers emits zero Engine calls");

    // Enabling one layer draws and publishes ONLY that layer.
    Check.That(!host.Switch("no.such.layer", true), "unknown layer returns false");
    Check.That(host.Switch("people.actors", true), "known layer switches on cleanly");
    Check.That(host.On.Contains("people.actors") && !host.On.Contains("creatures.labels"), "toggle state tracks each layer independently");
    Check.That(shown.Contains(new OverlaySetShowRequest("people.actors", true)), "switching on emits ShowOverlaySet(true)");

    host.Draw("overworld", new Vector3(10f, 5f, 20f), steps: 1, fromWithin: true);
    Check.Equal(1, peopleCollects, "enabled layer is drawn once per Draw");
    Check.Equal(0, creaturesCollects, "other disabled layer remains undrawn");
    Check.Equal(1, published.Count, "only enabled layer publishes to Engine");
    Check.Equal("people.actors", published[0].Name, "published set uses layer's stable name");
    Check.Equal(1, published[0].Items.Length, "published set carries collected overlay items");

    // Switching off notifies Off() and hides the Engine overlay set immediately.
    shown.Clear();
    Check.That(host.Switch("people.actors", false), "switching off enabled layer succeeds");
    Check.Equal(1, peopleOffs, "switching off invokes IOverlay.Off()");
    Check.That(shown.Contains(new OverlaySetShowRequest("people.actors", false)), "switching off emits ShowOverlaySet(false)");

    // AllOff turns off every remaining active layer cleanly.
    host.Switch("people.actors", true);
    host.Switch("creatures.labels", true);
    shown.Clear();
    host.AllOff();
    Check.Equal(0, host.On.Count(), "AllOff leaves zero enabled layers");
    Check.Equal(2, peopleOffs, "AllOff invokes IOverlay.Off() on active layers");
    Check.That(shown.Contains(new OverlaySetShowRequest("people.actors", false))
        && shown.Contains(new OverlaySetShowRequest("creatures.labels", false)),
        "AllOff hides every previously enabled overlay set");
});

Check.Section("WanderingDeveloperPages describes overlays JSON and builds shared DeveloperPages + Timings (#13098)", () =>
{
    List<OverlaySetRequest> published = [];
    List<OverlaySetShowRequest> shown = [];
    Overlays host = new(published.Add, shown.Add);
    host.Are([
        new TestOverlay("creatures.labels", "Creature \"status\" labels", on => on.Mark(Vector3.Zero, 0.25f, new Color(1, 1, 1, 1), true)),
        new TestOverlay("people.actors", "Resident beacons", on => on.Mark(Vector3.Zero, 0.25f, new Color(0, 1, 0, 1), true)),
        new TestOverlay("debug.rooms", "Room labels", _ => { }),
    ]);
    host.Switch("creatures.labels", true);

    // DescribeOverlaysJson emits valid escaped JSON preserving registration order, domain groups, and toggle state.
    using (JsonDocument doc = JsonDocument.Parse(WanderingDeveloperPages.DescribeOverlaysJson(host)))
    {
        JsonElement sets = doc.RootElement.GetProperty("sets");
        Check.Equal(3, sets.GetArrayLength(), "JSON catalog lists all 3 registered layers");
        Check.Equal("creatures.labels", sets[0].GetProperty("name").GetString(), "first set preserves registration order");
        Check.Equal("Creatures", sets[0].GetProperty("group").GetString(), "creatures.* maps to Creatures group");
        Check.Equal("Creature \"status\" labels", sets[0].GetProperty("description").GetString(), "description with quotes escapes cleanly");
        Check.That(sets[0].GetProperty("on").GetBoolean(), "enabled layer reports on=true");
        Check.Equal("People", sets[1].GetProperty("group").GetString(), "people.* maps to People group");
        Check.That(!sets[1].GetProperty("on").GetBoolean(), "disabled layer reports on=false");
        Check.Equal("Debug Rooms", sets[2].GetProperty("group").GetString(), "debug.* maps to Debug Rooms group");
    }

    // Shared Timings starts off (zero overhead) and records named Part spans once switched on via SlowDebugModule.
    Timings timings = new(() => "overworld");
    SlowDebugModule slowDebug = new(timings);
    Part samplePart = new("observation.sample");
    ProductUpdateFacts facts = default(ProductUpdateFacts) with { SimulationStep = 1, AdmittedStepCount = 1, HostElapsedSeconds = 0.016 };
    Check.That(!timings.IsOn, "Timings defaults to off for zero normal-play overhead");
    using (Timings.Update skipped = timings.Begin(in facts))
    {
        using (samplePart.Time())
        {
            _ = Math.Sqrt(144.0);
        }
    }
    Check.Equal(0, timings.Updates, "Timings records nothing while off");

    Check.That(slowDebug.On().Succeeded && timings.IsOn, "slow.on switches Timings on");
    using (Timings.Update timed = timings.Begin(in facts))
    {
        using (samplePart.Time())
        {
            _ = Math.Sqrt(144.0);
        }
    }
    Check.Equal(1, timings.Updates, "Timings records completed updates while on");
    Check.That(timings.Parts().Any(p => p.Path.SequenceEqual(["observation.sample"])), "Timings tracks named Part spans");
    Check.That(slowDebug.Parts().Succeeded && slowDebug.Parts().Message.Contains("observation.sample", StringComparison.Ordinal),
        "slow.parts reports named Part span");
    Check.That(slowDebug.Data().Succeeded, "slow.data returns JSON telemetry cleanly");
    Check.That(slowDebug.Off().Succeeded && !timings.IsOn, "slow.off switches Timings back off");

    // WanderingDeveloperPages builds all 6 expected DeveloperPages (including Blows, #13109) and serves valid menu.list / menu.data JSON.
    DeveloperObserveSnapshot snapshot = new(
        WorldBuilt: true,
        CameraMode: ObserverCameraMode.OverheadTown,
        Schematic: false,
        TimeScale: 15d,
        WeatherPreset: "clear",
        ClockSummary: "day=2 06:00",
        ObserverSummary: "mode=OverheadTown",
        ActiveTownSummary: "town=Port Lee",
        ActiveDebugRoom: DebugRoomCatalog.HardnessLabId,
        AutosaveSummary: "autosave=on",
        Residents: [new DeveloperResidentRow("abcd1234", "Margot Thibodeau", Followed: true)],
        Creatures: [new DeveloperCreatureRow(7, "collector#7 · Pursuing (40/40 hp)", "flank [68 (pack flanks wide)]", Followed: true)],
        FollowedExplain: "collector#7\n  why: chose flank (68: pack flanks wide) over pursue (60)");
    WanderingFighting sampleFighting = new();
    sampleFighting.Log.Switch(true);
    IReadOnlyList<DeveloperPage> pages = WanderingDeveloperPages.CreatePages(host, timings, () => snapshot, () => sampleFighting.Log);
    Check.Equal(6, pages.Count, "WanderingDeveloperPages creates 6 developer pages including Blows (#13109)");
    Check.That(pages.Select(p => p.Name).SequenceEqual(["overlays", "observe", "starts", "saving", "slow", "blows"]),
        $"developer pages keep expected tab order ({string.Join(", ", pages.Select(p => p.Name))})");

    IReadOnlyList<DeveloperPage> withGoods = WanderingDeveloperPages.CreatePages(
        host, timings, () => snapshot, () => sampleFighting.Log, () => "Purse: 2 silver 6 copper");
    Check.Equal(7, withGoods.Count, "WanderingDeveloperPages adds Goods & Trade page when supplied (#13113)");
    Check.Equal("goods", withGoods[^1].Name, "Goods & Trade developer page uses slug 'goods' (#13113)");

    IReadOnlyList<DeveloperPage> withNoticing = WanderingDeveloperPages.CreatePages(
        host, timings, () => snapshot, () => sampleFighting.Log, () => "Purse: 2 silver 6 copper", () => "watchers=4 traces=1");
    Check.Equal(8, withNoticing.Count, "WanderingDeveloperPages adds Noticing page when supplied (#13112)");
    Check.Equal("noticing", withNoticing[^1].Name, "Noticing developer page uses slug 'noticing' (#13112)");

    IReadOnlyList<DeveloperPage> withDays = WanderingDeveloperPages.CreatePages(
        host, timings, () => snapshot, () => sampleFighting.Log, () => "Purse: 2 silver 6 copper", () => "watchers=4 traces=1", () => "Town: Port Lee · Governing reasons: their day=12");
    Check.Equal(9, withDays.Count, "WanderingDeveloperPages adds People's Days page when supplied (#13114)");
    Check.Equal("days", withDays[^1].Name, "People's Days developer page uses slug 'days' (#13114)");

    IReadOnlyList<DeveloperPage> withMinds = WanderingDeveloperPages.CreatePages(
        host, timings, () => snapshot, () => sampleFighting.Log, () => "Purse: 2 silver 6 copper", () => "watchers=4 traces=1", () => "Town: Port Lee · Governing reasons: their day=12", () => "Awake creatures: 1 · Followed: creature:7\n#7 collector [flank]");
    Check.Equal(10, withMinds.Count, "WanderingDeveloperPages adds Minds page when supplied (#13246)");
    Check.Equal("minds", withMinds[^1].Name, "Minds developer page uses slug 'minds' (#13246)");

    BlowsDebugModule blowsDebug = new(() => sampleFighting.Log);
    Check.That(blowsDebug.List().Succeeded, "blows.list succeeds cleanly (#13109)");
    Check.That(blowsDebug.Data().Succeeded, "blows.data returns JSON cleanly (#13109)");

    // #13111: BlastsOverlay registers cleanly under shared Overlays with group "Blasts".
    Overlays blastsOverlayHost = new(_ => { }, _ => { });
    blastsOverlayHost.Are([sampleFighting.CreateOverlay(), sampleFighting.CreateBlastsOverlay()]);
    blastsOverlayHost.Switch("blasts", true);
    Check.That(blastsOverlayHost.On.Contains("blasts"), "BlastsOverlay toggles under shared Overlays (#13111)");
    Check.That(WanderingDeveloperPages.DescribeOverlaysJson(blastsOverlayHost).Contains("\"group\":\"Blasts\"", StringComparison.Ordinal),
        "DescribeOverlaysJson categorizes blasts overlay under Blasts group (#13111)");

    // #13112: NoticingOverlay registers cleanly under shared Overlays with name "noticing" and group "Noticing".
    using (EngineTestHost noticingHost = EngineTestHost.Create(new EngineTestHostOptions()))
    {
        noticingHost.Call(engine =>
        {
            SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            Knowledge knowledge = new(new StubKnowingRules());
            Noticing sharedNoticing = new(new StubNoticingRules(), new Barriers(engine.Spatial, session), knowledge);
            NoticingOverlay noticingOverlay = new(sharedNoticing);
            Overlays noticingOverlayHost = new(_ => { }, _ => { });
            noticingOverlayHost.Are([noticingOverlay]);
            Check.Equal("noticing", noticingOverlay.Name, "NoticingOverlay registers under name 'noticing' (#13112)");
            noticingOverlayHost.Switch("noticing", true);
            Check.That(noticingOverlayHost.On.Contains("noticing"), "NoticingOverlay toggles under shared Overlays (#13112)");
            Check.That(WanderingDeveloperPages.DescribeOverlaysJson(noticingOverlayHost).Contains("\"group\":\"Noticing\"", StringComparison.Ordinal),
                "DescribeOverlaysJson categorizes noticing overlay under Noticing group (#13112)");
        });
    }

    OverlaysDebugModule overlaysDebug = new(host);
    Check.That(overlaysDebug.List().Succeeded && overlaysDebug.List().Message.Contains("creatures.labels", StringComparison.Ordinal),
        "overlays.list reports registered overlays");
    Check.That(overlaysDebug.On("people.actors").Succeeded && host.On.Contains("people.actors"), "overlays.on enables named overlay");
    Check.That(overlaysDebug.Off("all").Succeeded && !host.On.Any(), "overlays.off all disables all active overlays");

    // Collect every registered [DebugCommand] name and exact parameter arity (matching DebugCommandCatalogGenerator.cs:329).
    Dictionary<string, int> registeredCommands = new(StringComparer.Ordinal)
    {
        ["craft.world.hour"] = 1, // WorldConditionsDebugModule.Hour(double hour)
        ["craft.creature.explain"] = 1, // CreatureDebugModule.Explain(string which)
    };
    foreach (Type moduleType in new[]
    {
        typeof(ObserverDebugModule),
        typeof(TimeDebugModule),
        typeof(PeopleDebugModule),
        typeof(DebugRoomDebugModule),
        typeof(CraftSurvive.Game.Modules.World.MenuDebugModule),
        typeof(SaveDebugModule),
        typeof(OverlaysDebugModule),
        typeof(SlowDebugModule),
        typeof(BlowsDebugModule),
        typeof(ViewDebugModule),
        typeof(InspectDebugModule),
        typeof(CraftSurvive.Game.Modules.Trading.TradeDebugModule),
        typeof(CraftSurvive.Game.Modules.Noticing.NoticingDebugModule),
    })
    {
        foreach (MethodInfo method in moduleType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (method.GetCustomAttribute<DebugCommandAttribute>() is { } attr)
                registeredCommands[attr.Name] = method.GetParameters().Length;
        }
    }

    static IEnumerable<string> ExtractPageCommands(JsonElement lines)
    {
        foreach (JsonElement line in lines.EnumerateArray())
        {
            if (line.TryGetProperty("command", out JsonElement cmd) && cmd.ValueKind == JsonValueKind.String)
                yield return cmd.GetString()!;
            if (line.TryGetProperty("on", out JsonElement onCmd) && onCmd.ValueKind == JsonValueKind.String)
                yield return onCmd.GetString()!;
            if (line.TryGetProperty("off", out JsonElement offCmd) && offCmd.ValueKind == JsonValueKind.String)
                yield return offCmd.GetString()!;
            if (line.TryGetProperty("choices", out JsonElement choices) && choices.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement choice in choices.EnumerateArray())
                {
                    if (choice.TryGetProperty("command", out JsonElement choiceCmd) && choiceCmd.ValueKind == JsonValueKind.String)
                        yield return choiceCmd.GetString()!;
                }
            }
        }
    }

    WorldsMenuDebugModule menuDebug = new(() => pages);
    Check.That(menuDebug.List().Succeeded && menuDebug.List().Message.Contains("observe", StringComparison.Ordinal),
        "menu.list lists developer menu pages");
    List<string> allEmittedCommands = [];
    foreach (string pageName in new[] { "overlays", "observe", "starts", "saving", "slow" })
    {
        DebugCommandResult pageRes = menuDebug.Data(pageName);
        Check.That(pageRes.Succeeded, $"menu.data '{pageName}' succeeds");
        using JsonDocument pageDoc = JsonDocument.Parse(pageRes.Message);
        Check.Equal(pageName, pageDoc.RootElement.GetProperty("page").GetString(), $"menu.data returns requested page '{pageName}'");
        JsonElement lines = pageDoc.RootElement.GetProperty("lines");
        Check.That(lines.GetArrayLength() > 0, $"page '{pageName}' renders non-empty developer lines");
        if (pageName is "observe" or "starts")
        {
            bool hasHelpPanel = false;
            foreach (JsonElement line in lines.EnumerateArray())
            {
                if (line.TryGetProperty("kind", out JsonElement kind) && kind.GetString() == "panel"
                    && line.TryGetProperty("text", out JsonElement heading) && (heading.GetString() ?? "").Contains("How to play now", StringComparison.Ordinal)
                    && line.TryGetProperty("lines", out JsonElement panelLines) && panelLines.GetArrayLength() > 0)
                {
                    hasHelpPanel = true;
                    break;
                }
            }
            Check.That(hasHelpPanel, $"page '{pageName}' emits structured PageLines.Panel 'How to play now' (#13195)");
        }
        allEmittedCommands.AddRange(ExtractPageCommands(lines));
    }

    // Verify BuildPlayHelp adapts cleanly between walking and observer camera modes (#13195).
    (string walkHeading, IReadOnlyList<string> walkLines) = WanderingDeveloperPages.BuildPlayHelp(null, ObserverCameraMode.Off, "overworld");
    Check.That(walkHeading.Contains("walking", StringComparison.Ordinal) && walkLines.Count >= 3,
        "BuildPlayHelp emits walking controls panel for first-person mode (#13195)");
    (string obsHeading, IReadOnlyList<string> obsLines) = WanderingDeveloperPages.BuildPlayHelp(null, ObserverCameraMode.OverheadTown, "town:port");
    Check.That(obsHeading.Contains("overhead town", StringComparison.Ordinal) && obsLines.Any(l => l.Contains("Observer camera", StringComparison.Ordinal)),
        "BuildPlayHelp emits observer camera controls panel when overhead camera is active (#13195)");

    // Verify Goods & Trade developer page emits valid registered TradeDebugModule commands (#13113).
    WorldsMenuDebugModule goodsMenuDebug = new(() => withGoods);
    DebugCommandResult goodsRes = goodsMenuDebug.Data("goods");
    Check.That(goodsRes.Succeeded, "menu.data 'goods' succeeds (#13113)");
    using (JsonDocument goodsDoc = JsonDocument.Parse(goodsRes.Message))
    {
        JsonElement goodsLines = goodsDoc.RootElement.GetProperty("lines");
        Check.That(goodsLines.GetArrayLength() > 0, "Goods & Trade page renders non-empty lines (#13113)");
        allEmittedCommands.AddRange(ExtractPageCommands(goodsLines));
    }

    // Verify Noticing developer page emits valid registered NoticingDebugModule commands (#13112).
    WorldsMenuDebugModule noticingMenuDebug = new(() => withNoticing);
    DebugCommandResult noticingRes = noticingMenuDebug.Data("noticing");
    Check.That(noticingRes.Succeeded, "menu.data 'noticing' succeeds (#13112)");
    using (JsonDocument noticingDoc = JsonDocument.Parse(noticingRes.Message))
    {
        JsonElement noticingLines = noticingDoc.RootElement.GetProperty("lines");
        Check.That(noticingLines.GetArrayLength() > 0, "Noticing page renders non-empty lines (#13112)");
        allEmittedCommands.AddRange(ExtractPageCommands(noticingLines));
    }

    // Verify People's Days developer page emits valid registered PeopleDebugModule commands (#13114).
    WorldsMenuDebugModule daysMenuDebug = new(() => withDays);
    DebugCommandResult daysRes = daysMenuDebug.Data("days");
    Check.That(daysRes.Succeeded, "menu.data 'days' succeeds (#13114)");
    using (JsonDocument daysDoc = JsonDocument.Parse(daysRes.Message))
    {
        JsonElement daysLines = daysDoc.RootElement.GetProperty("lines");
        Check.That(daysLines.GetArrayLength() > 0, "People's Days page renders non-empty lines (#13114)");
        allEmittedCommands.AddRange(ExtractPageCommands(daysLines));
    }

    // Verify Minds developer page and Observe creature rows emit valid registered commands (#13246).
    WorldsMenuDebugModule mindsMenuDebug = new(() => withMinds);
    DebugCommandResult mindsRes = mindsMenuDebug.Data("minds");
    Check.That(mindsRes.Succeeded, "menu.data 'minds' succeeds (#13246)");
    using (JsonDocument mindsDoc = JsonDocument.Parse(mindsRes.Message))
    {
        JsonElement mindsLines = mindsDoc.RootElement.GetProperty("lines");
        Check.That(mindsLines.GetArrayLength() > 0, "Minds page renders non-empty lines (#13246)");
        allEmittedCommands.AddRange(ExtractPageCommands(mindsLines));
    }
    Check.That(allEmittedCommands.Contains("debug.observe.follow creature:7"), "Observe creature row emits debug.observe.follow creature:<id> (#13246)");
    Check.That(allEmittedCommands.Contains("craft.creature.explain 7"), "Observe creature row emits craft.creature.explain <id> (#13246)");
    Check.That(allEmittedCommands.Contains("people.list"), "Minds page emits people.list (#13246)");
    Check.That(allEmittedCommands.Contains("craft.creature.explain nearest"), "Minds page emits craft.creature.explain nearest (#13246)");

    // Verify R13098-2 (active debug room buttons) and R13098-3 (Observe Inspect town argument) and exact command arity across every page.
    Check.That(allEmittedCommands.Contains("craft.debugroom.reset"), "Starts active-room Reset emits registered craft.debugroom.reset (R13098-2)");
    Check.That(allEmittedCommands.Contains("craft.debugroom.leave"), "Starts active-room Return emits registered craft.debugroom.leave (R13098-2)");
    Check.That(!allEmittedCommands.Any(c => c.StartsWith("craft.room.", StringComparison.Ordinal)), "No nonexistent craft.room.* commands emitted (R13098-2)");
    string inspectCmd = allEmittedCommands.Single(c => c.StartsWith("craft.people.inspect ", StringComparison.Ordinal));
    Check.Equal("craft.people.inspect abcd1234 near", inspectCmd, "Observe Inspect emits both person hex and near town argument (R13098-3)");

    foreach (string cmdLine in allEmittedCommands)
    {
        if (cmdLine.StartsWith("engine.", StringComparison.Ordinal)) continue;
        Check.That(DebugCommandLine.TryTokenize(cmdLine, out string[] tokens, out string tokErr) && tokens.Length >= 1,
            $"developer page command tokenizes cleanly: '{cmdLine}' ({tokErr})");
        Check.That(registeredCommands.TryGetValue(tokens[0], out int expectedArity),
            $"developer page command '{tokens[0]}' is registered on a real DebugCommand module (from '{cmdLine}')");
        Check.Equal(expectedArity, tokens.Length - 1,
            $"developer page command '{cmdLine}' supplies exact required parameter count ({expectedArity})");
    }

    // Verify the exact emitted Inspect and active-room commands dispatch cleanly to real PeopleDebugModule and DebugRoomDebugModule.
    string? inspectedPerson = null, inspectedTown = null;
    PeopleDebugModule peopleDebug = new(
        census: _ => "",
        inspect: (person, town) => { inspectedPerson = person; inspectedTown = town; return $"resident={person}@{town}"; },
        schedule: (_, _, _) => "",
        live: _ => "",
        presence: () => "",
        notables: () => "",
        hurt: (_, _) => "",
        fit: (_, _) => "",
        days: () => "Town: Port Lee · Governing reasons: their day=12");
    Check.Equal("Town: Port Lee · Governing reasons: their day=12", peopleDebug.Days(), "craft.people.days dispatches cleanly (#13114)");
    Check.That(DebugCommandLine.TryTokenize(inspectCmd, out string[] inspectTokens, out _) && inspectTokens.Length == 3,
        "emitted Inspect action tokenizes to command + person + town");
    string inspectOut = peopleDebug.Inspect(inspectTokens[1], inspectTokens[2]);
    Check.Equal("abcd1234", inspectedPerson, "Inspect action resolves resident hex");
    Check.Equal("near", inspectedTown, "Inspect action passes near town argument");
    Check.Equal("resident=abcd1234@near", inspectOut, "PeopleDebugModule.Inspect resolves emitted action cleanly");

    int roomResets = 0, roomLeaves = 0;
    DebugRoomDebugModule roomDebug = new(
        listRooms: () => "",
        enterRoom: _ => "",
        leaveRoom: () => { roomLeaves++; return "left"; },
        resetRoom: () => { roomResets++; return "reset"; },
        readout: () => "",
        digStrength: _ => "");
    Check.Equal("reset", roomDebug.ResetRoom(), "craft.debugroom.reset dispatches cleanly");
    Check.Equal("left", roomDebug.LeaveRoom(), "craft.debugroom.leave dispatches cleanly");
    Check.Equal(1, roomResets, "reset handler invoked");
    Check.Equal(1, roomLeaves, "leave handler invoked");
});

Check.Section("RustyWorlds.Developing.Overlays publishes real OverlayItems through EngineTestHost cleanly (#11665, #13098)", () =>
{
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        Overlays overlays = new(engine.Graphics.PublishOverlaySet, engine.Graphics.ShowOverlaySet);
        overlays.Are([new TestOverlay("observation.smoke", "EngineTestHost smoke primitives", on =>
        {
            Vector3 p = Vector3.Zero;
            OverlayPlace world = new(OverlaySpace.World, 0, 0);
            on.Mark(p, 0.3f, new Color(0.2f, 0.9f, 0.4f, 1f), true);
            OverlayItem seg = OverlayItem.Segment(world, p, p + new Vector3(2f, 0f, 0f), new Color(0.3f, 0.8f, 1f, 1f), true);
            OverlayItem box = OverlayItem.WireBox(world, p + Vector3.UnitY, new Vector3(0.4f, 0.9f, 0.4f), Quaternion.Identity, new Color(1f, 0.8f, 0.2f, 1f), true);
            OverlayItem lbl = OverlayItem.Label(world, p + new Vector3(0f, 2f, 0f), "smoke", new Color(1f, 1f, 1f, 1f), true);
            on.Add(in seg);
            on.Add(in box);
            on.Add(in lbl);
        })]);

        Check.That(overlays.Switch("observation.smoke", true), "smoke layer enables on EngineTestHost");
        overlays.Draw("overworld", new Vector3(100f, 12f, -50f), steps: 1, fromWithin: true);
        Check.Equal(1, overlays.On.Count(), "smoke layer stays enabled after draw");
        overlays.AllOff();
        overlays.Are();
        Check.Equal(0, overlays.Here.Count, "Are() cleans up registered overlays cleanly");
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
        using PlayerInputState playerInput = new(engine);

        static ProductInputEvent KeyEvent(KeyboardControl key, InputEdge edge) =>
            default(ProductInputEvent) with { Kind = InputEventKind.Key, Keyboard = key, Edge = edge };

        // 1. Update player input with sprint + movement + one-shot Use / HotbarUse / Primary / Cast / HotbarPick.
        ProductInputEvent[] activeInputs =
        [
            KeyEvent(KeyboardControl.KeyW, InputEdge.Pressed),
            KeyEvent(KeyboardControl.ShiftLeft, InputEdge.Pressed),
            KeyEvent(KeyboardControl.KeyE, InputEdge.Pressed),
            KeyEvent(KeyboardControl.KeyR, InputEdge.Pressed),
            KeyEvent(KeyboardControl.KeyJ, InputEdge.Pressed),
            KeyEvent(KeyboardControl.KeyC, InputEdge.Pressed),
            KeyEvent(KeyboardControl.Digit2, InputEdge.Pressed),
        ];
        PlayerInputFrame beforeObserver = playerInput.Consume(activeInputs, 1f / 60f);
        Check.That(beforeObserver.IsSprinting && playerInput.LastFrame.IsSprinting, "non-neutral input produces active sprinting before observation");
        Check.That(playerInput.LastFrame.UseRequested && playerInput.LastFrame.HotbarUseRequested && playerInput.LastFrame.PrimaryPressed && playerInput.LastFrame.CastRequested,
            "non-neutral input sets UseRequested, HotbarUseRequested, PrimaryPressed, and CastRequested");
        Check.Equal(1, playerInput.LastFrame.HotbarPick, "Digit2 selects hotbar slot 1");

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
            Check.That(!anchored.UseRequested && !anchored.HotbarUseRequested && !anchored.PrimaryPressed && !anchored.CastRequested,
                $"anchored frame {frame}: Use/HotbarUse/Primary/Cast never repeat while anchored");
            Check.Equal(-1, anchored.HotbarPick, $"anchored frame {frame}: HotbarPick keeps -1 no-selection sentinel");
            Check.Equal(0, anchored.HotbarSteps, $"anchored frame {frame}: HotbarSteps is 0");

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
    Overlays overlayHost = new(_ => { }, _ => { });
    overlayHost.Are([
        new TestOverlay("people.actors", "Actor beacons", _ => { }),
        new TestOverlay("people.anchors", "Town anchors", _ => { }),
    ]);
    UiValue projected = ProductUiProjection.Create(
        sceneFacts: null, player: null, discovery: null, actions: null, conditions: null, survival: null, inventory: null, dungeon: null,
        menu: new GameMenuUiFacts(
            Paused: false,
            QuitAvailable: true,
            OnTitle: menu.OnTitle,
            HasWorld: true,
            DebugStartsJson: menu.DescribePresetsJson(),
            OverlayLayersJson: WanderingDeveloperPages.DescribeOverlaysJson(overlayHost)));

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
        Overlays overlays = new(publishedOverlays.Add, _ => { });
        overlays.Are([
            new TestOverlay("people.actors", "Resident beacons", on => on.Mark(on.At, 0.3f, new Color(0.2f, 0.9f, 0.4f, 1f), true)),
            new TestOverlay("people.anchors", "Town anchors", on => on.Mark(on.At, 0.3f, new Color(0.9f, 0.8f, 0.2f, 1f), true)),
        ]);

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
                FocusWorldPos: () => observer.FocusWorldPos,
                OnLaunched: _ => onLaunchedCalls++));

        CraftSurvive.Game.Modules.World.MenuDebugModule debug = new(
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
                if (!StartupMenu.TryParseLaunchOptions(hour, weather, scale, schematic, ov, out DebugStartLaunchOptions options, out string error))
                    return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, error);
                try
                {
                    DebugStartPlan plan = menu.ResolveLaunch(preset, options);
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
        Check.That(overlays.On.Contains("people.actors") && overlays.On.Contains("people.anchors"), "preset default overlays enabled");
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
        Check.Equal(0, overlays.On.Count(), "first-person study clears previous overlays");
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

        // 6. Positional 6-argument command line (#12661 R12661-2): preserves full unquoted 6-arg dispatch and '-' defaults.
        Check.That(DebugCommandLine.TryTokenize($"debug.start.launch {StartupMenu.PortLeeWalkId} 13 clear 1 off none", out string[] sixArgTokens, out _)
            && sixArgTokens.Length == 7, "unquoted 6-arg debug.start.launch tokenizes to 7 tokens matching generated catalog dispatch");
        DebugCommandResult sixArgs = debug.LaunchDebugStart(sixArgTokens[1], sixArgTokens[2], sixArgTokens[3], sixArgTokens[4], sixArgTokens[5], sixArgTokens[6]);
        Check.That(sixArgs.Succeeded, $"debug.start.launch accepts all 6 unquoted positional args ({sixArgs.Message})");
        Check.Equal("Port Lee", lastGotoTown, "6-arg port-lee-walk targets Port Lee");
        Check.Equal(13.0, lastSetHour, "6-arg launch applies hour");
        Check.Equal(WeatherOverridePreset.Clear, time.WeatherPreset, "6-arg launch applies weather");
        Check.Equal(1d, time.Scale, "6-arg launch applies scale");
        Check.That(!observer.Schematic, "6-arg launch applies schematic off");
        Check.Equal(0, overlays.On.Count(), "6-arg launch with overlays=none clears overlays");

        // '-' placeholder keeps preset defaults without needing empty quotes on the command line.
        Check.That(DebugCommandLine.TryTokenize($"debug.start.launch {StartupMenu.PortLeeObserverId} - - - - -", out string[] dashTokens, out _)
            && dashTokens.Length == 7, "unquoted 6-arg '-' default form tokenizes to 7 tokens");
        DebugCommandResult dashDefaults = debug.LaunchDebugStart(dashTokens[1], dashTokens[2], dashTokens[3], dashTokens[4], dashTokens[5], dashTokens[6]);
        Check.That(dashDefaults.Succeeded, $"debug.start.launch accepts '-' default placeholders ({dashDefaults.Message})");
        Check.Equal(6.0, lastSetHour, "'-' placeholder keeps port-lee-observer default hour 6.0");
        Check.Equal(WeatherOverridePreset.Auto, time.WeatherPreset, "'-' placeholder keeps default weather");
        Check.Equal(15d, time.Scale, "'-' placeholder keeps default 15x scale");
        Check.That(!observer.Schematic, "'-' placeholder keeps default schematic off");
        Check.That(overlays.On.Contains("people.actors") && overlays.On.Contains("people.anchors"), "'-' placeholder keeps default overlays");

        // C# optional-parameter defaults remain usable directly and ready when ProductGenerator adds optional-param dispatch.
        DebugCommandResult defaultArgs = debug.LaunchDebugStart(StartupMenu.PortLeeWalkId);
        Check.That(defaultArgs.Succeeded, $"LaunchDebugStart C# defaults work with preset only ({defaultArgs.Message})");
        Check.Equal(10.0, lastSetHour, "preset-only port-lee-walk keeps default hour 10.0");

        // Invalid override values return InvalidArguments with clear messages.
        DebugCommandResult badHour = debug.LaunchDebugStart(StartupMenu.PortLeeWalkId, "noon", "-", "-", "-", "-");
        Check.Equal(DebugCommandStatus.InvalidArguments, badHour.Status, "non-numeric hour returns InvalidArguments");
        Check.That(badHour.Message.Contains("Invalid hour", StringComparison.Ordinal), "bad hour error names hour");
        DebugCommandResult badWeather = debug.LaunchDebugStart(StartupMenu.PortLeeWalkId, "12", "hail", "-", "-", "-");
        Check.Equal(DebugCommandStatus.InvalidArguments, badWeather.Status, "unknown weather returns InvalidArguments");
        DebugCommandResult badScale = debug.LaunchDebugStart(StartupMenu.PortLeeWalkId, "12", "clear", "fast", "-", "-");
        Check.Equal(DebugCommandStatus.InvalidArguments, badScale.Status, "non-numeric scale returns InvalidArguments");
        DebugCommandResult badSchematic = debug.LaunchDebugStart(StartupMenu.PortLeeWalkId, "12", "clear", "1", "maybe", "-");
        Check.Equal(DebugCommandStatus.InvalidArguments, badSchematic.Status, "invalid schematic returns InvalidArguments");
        Check.That(badSchematic.Message.Contains("schematic on|off", StringComparison.Ordinal), "bad schematic error states expected tokens");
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
        Overlays overlays = new(_ => { }, _ => { });
        overlays.Are([new TestOverlay("debug.rooms", "Room labels", _ => { })]);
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
                FocusWorldPos: () => Vector3.Zero,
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
        Check.That(overlays.On.Contains("debug.rooms"), "debug.rooms overlay enabled on room launch");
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
                DebugStartsJson: menu.DescribePresetsJson(), OverlayLayersJson: WanderingDeveloperPages.DescribeOverlaysJson(overlays), ActiveDebugRoom: DebugRoomCatalog.HardnessLabId));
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
    Check.Equal(39, WeaponCatalog.All.Count, "WeaponCatalog defines all 39 frontier weapons, bayonets, tools, firearms, and fists");
    Check.Equal(BayonetMountKind.Socket, WeaponCatalog.BayonetMountFor(WeaponCatalog.FlintlockMusketId), "FlintlockMusket accepts a socket bayonet");
    Check.Equal(BayonetMountKind.Socket, WeaponCatalog.BayonetMountFor(WeaponCatalog.RifledMusketId), "RifledMusket accepts a socket bayonet");
    Check.Equal(BayonetMountKind.SwordBar, WeaponCatalog.BayonetMountFor(WeaponCatalog.MilitaryRifleId), "MilitaryRifle accepts a side-bar sword bayonet");
    Check.Equal(BayonetMountKind.IntegratedSpring, WeaponCatalog.BayonetMountFor(WeaponCatalog.BrassBlunderbussId), "BrassBlunderbuss uses an integrated spring bayonet");
    Check.Equal(BayonetMountKind.None, WeaponCatalog.BayonetMountFor(WeaponCatalog.PercussionRifleId), "Civilian Hawken PercussionRifle stays unlugged");
    Check.Equal(BayonetMountKind.None, WeaponCatalog.BayonetMountFor(WeaponCatalog.KentuckyRifleId), "Civilian KentuckyRifle stays unlugged");
    Check.Equal(BayonetMountKind.None, WeaponCatalog.BayonetMountFor(WeaponCatalog.DoubleBarrelFowlerId), "Civilian DoubleBarrelFowler stays unlugged");
    Check.Equal(BayonetMountKind.None, WeaponCatalog.BayonetMountFor(WeaponCatalog.CoachGunId), "Civilian CoachGun stays unlugged");
    Check.Equal(BayonetMountKind.None, WeaponCatalog.BayonetMountFor(WeaponCatalog.BreechCarbineId), "Cavalry BreechCarbine stays unlugged");
    Check.Equal(BayonetMountKind.None, WeaponCatalog.BayonetMountFor(WeaponCatalog.RevolvingRifleId), "RevolvingRifle stays unlugged");
    Check.That(WeaponCatalog.SupportsDetachableStock(WeaponCatalog.DragoonRevolverId), "1848 DragoonRevolver supports detachable shoulder stock");
    WanderingFighting machine = new();
    machine.Log.Switch(true);
    Check.Equal(WeaponCatalog.BladeId, machine.Equipped.Id, "WanderingFighting defaults to Frontier Blade");
    machine.EquipRightImmediate(WeaponCatalog.SpearId);
    Check.Equal(WeaponCatalog.SpearId, machine.Equipped.Id, "EquipRightImmediate puts Spear ready in hand");
    Check.That(machine.BeginSwing() && machine.Busy && machine.Phase == MeleeSwingPhase.Windup, "BeginSwing enters Windup phase via shared Doing");
    Check.That(HeldTimeline.TryPhaseTiming(machine.PlayerDoing, Hands.Right, out PhaseTiming spearTiming, out float spearElapsed, out MotionPhase spearPhase)
        && spearPhase == MotionPhase.Windup && spearElapsed <= 0.001f && spearTiming.Windup > 0f,
        "HeldTimeline.TryPhaseTiming reports live Windup timing on real Doing (#13194)");

    // Mid-swing switch via HeldHands (#13194): requesting Hatchet during wind-up keeps Spear shown through contact,
    // completes the spear swing, and swaps to Hatchet while lowered during recovery!
    Check.That(machine.Select(WeaponCatalog.HatchetId), "mid-swing Select queues Hatchet through HeldHands (#13194)");
    Check.Equal(WeaponCatalog.HatchetId, machine.Equipped.Id, "Requested item updates to Hatchet immediately");
    Check.Equal(WeaponCatalog.SpearId, machine.ShownWeapon.Id, "Shown item stays Spear while wind-up/contact completes (#13194)");

    bool sawActive = false, sawRecovery = false, sawSwapped = false;
    int activeFrames = 0;
    for (int i = 0; i < 120 && (machine.Busy || machine.IsChangingHands); i++)
    {
        FightingStepOutcome stepOut = machine.Step(1f / 60f);
        if (stepOut.ActiveWindow) { sawActive = true; activeFrames++; }
        if (machine.Phase == MeleeSwingPhase.Recovery) sawRecovery = true;
        if (stepOut.Held.Right.Swapped)
        {
            sawSwapped = true;
            Check.Equal(WeaponCatalog.SpearId, stepOut.Held.Right.From, "swap departs from Spear");
            Check.Equal(WeaponCatalog.HatchetId, stepOut.Held.Right.To, "swap lands on Hatchet");
        }
    }
    Check.That(sawActive && activeFrames >= 3 && sawRecovery && !machine.Busy && machine.Phase == MeleeSwingPhase.Idle,
        $"shared Doing swing completes Windup -> Active ({activeFrames} frames) -> Recovery -> Idle cleanly (#13109)");
    Check.That(sawSwapped && machine.ShownWeapon.Id == WeaponCatalog.HatchetId && !machine.IsChangingHands,
        "queued mid-swing switch completes swap while lowered and raises Hatchet ready (#13194)");
    Check.Equal(1, machine.SwingCount, "SwingCount increments once per completed swing");

    // 2b. Shared Guard (weapon frontal block, rear bypass, guard holds right switch while left switches freely, and Patch's unarmed kung-fu parry window, #13109/#13194).
    machine.EquipRightImmediate(WeaponCatalog.BladeId);
    machine.EquipOffHandImmediate("lantern");
    for (int i = 0; i < 15; i++) machine.Step(0.02f, wantsGuard: true, guardForbidden: false, equippedGuardBonus: 2);
    Check.That(machine.IsGuarding && machine.GuardHeight >= WanderingFighting.GuardCountsFrom, "holding guard raises Blade guard");
    Check.Equal(DoingIs.Guard, machine.PlayerDoing.Of(Hands.Right).Is, "active right-hand guard is visible on Doing.Of(Right) (#13194)");

    // While guarding right hand: requesting Hatchet in Right waits, while putting away Left lantern completes immediately!
    Check.That(machine.Select(WeaponCatalog.HatchetId), "request Hatchet while guarding");
    machine.SelectOffHand(null);
    for (int i = 0; i < 15; i++) machine.Step(0.02f, wantsGuard: true, guardForbidden: false, equippedGuardBonus: 2);
    Check.Equal(WeaponCatalog.BladeId, machine.ShownWeapon.Id, "right-hand guard holds Blade up without lowering (#13194)");
    Check.Equal(HeldPhase.Waiting, machine.SampleRight.Phase, "right hand stays in HeldPhase.Waiting while guarding (#13194)");
    Check.That(machine.SampleLeft.IsEmpty && machine.SampleLeft.IsReady, "left off-hand switch completes independently during right-hand guard (#13194)");
    machine.EquipRightImmediate(WeaponCatalog.BladeId);
    for (int i = 0; i < 15; i++) machine.Step(0.02f, wantsGuard: true, guardForbidden: false, equippedGuardBonus: 2);

    int playerHp = 50;
    IncomingStrikeResolution frontGuarded = machine.ResolveCreatureStrike(new IncomingStrikeRequest(
        CreatureId: 10,
        StrikerName: "gaunt#10",
        Attack: new AttackProfile(Accuracy: 100, Power: 12, Type: DamageType.Cutting),
        PlayerDefence: new DefenceProfile(10, new ArmourProfile(0)),
        Roll: CombatRules.MaximumRoll,
        StrikerWorld: new Vector3(0f, 0f, -1.5f),
        PlayerFeetWorld: Vector3.Zero,
        PlayerForward: -Vector3.UnitZ,
        PlayerMaximumHealth: 50,
        PlayerCanBeHit: true,
        StrikerUnarmed: false,
        Heavy: false,
        PushMetres: 0.4f,
        GuardCost: 20f,
        EquippedGuardBonus: 2,
        ApplyPlayerHarm: dmg => { playerHp -= dmg; return playerHp; }));
    Check.That(frontGuarded.Guarded && !frontGuarded.Landed && playerHp == 50,
        $"frontal Blade guard stops incoming blow cleanly (guarded={frontGuarded.Guarded}, dmg={frontGuarded.Damage})");

    IncomingStrikeResolution backHit = machine.ResolveCreatureStrike(new IncomingStrikeRequest(
        CreatureId: 10,
        StrikerName: "gaunt#10",
        Attack: new AttackProfile(Accuracy: 100, Power: 12, Type: DamageType.Cutting),
        PlayerDefence: new DefenceProfile(10, new ArmourProfile(0)),
        Roll: CombatRules.MaximumRoll,
        StrikerWorld: new Vector3(0f, 0f, 1.5f),
        PlayerFeetWorld: Vector3.Zero,
        PlayerForward: -Vector3.UnitZ,
        PlayerMaximumHealth: 50,
        PlayerCanBeHit: true,
        StrikerUnarmed: false,
        Heavy: false,
        PushMetres: 0.4f,
        GuardCost: 20f,
        EquippedGuardBonus: 2,
        ApplyPlayerHarm: dmg => { playerHp -= dmg; return playerHp; }));
    Check.That(!backHit.Guarded && backHit.Landed && playerHp < 50,
        $"rear blow bypasses frontal guard and deals damage (hp={playerHp})");

    // Unarmed kung-fu parry: fresh guard (<= 0.25s) parries claws and staggers attacker; held past 0.25s lets claws through!
    machine.Reset();
    machine.EquipRightImmediate(WeaponCatalog.FistsId);
    for (int i = 0; i < 8; i++) machine.Step(0.02f, wantsGuard: true, guardForbidden: false, equippedGuardBonus: 0); // 0.16s up (fresh <= 0.25s)
    int hpBeforeParry = 50;
    IncomingStrikeResolution parryRes = machine.ResolveCreatureStrike(new IncomingStrikeRequest(
        CreatureId: 11,
        StrikerName: "runner#11",
        Attack: new AttackProfile(Accuracy: 100, Power: 10, Type: DamageType.Cutting),
        PlayerDefence: new DefenceProfile(10, new ArmourProfile(0)),
        Roll: CombatRules.MaximumRoll,
        StrikerWorld: new Vector3(0f, 0f, -1.5f),
        PlayerFeetWorld: Vector3.Zero,
        PlayerForward: -Vector3.UnitZ,
        PlayerMaximumHealth: 50,
        PlayerCanBeHit: true,
        StrikerUnarmed: false,
        Heavy: false,
        PushMetres: 0.4f,
        GuardCost: 20f,
        EquippedGuardBonus: 0,
        ApplyPlayerHarm: dmg => { hpBeforeParry -= dmg; return hpBeforeParry; }));
    Check.That(parryRes.Parried && !parryRes.Landed && hpBeforeParry == 50 && machine.IsCreatureStaggered(11),
        "fresh unarmed guard parries claws and staggers attacker (#13109)");

    // Hold unarmed guard past 0.25s window -> claws get through!
    for (int i = 0; i < 20; i++) machine.Step(0.02f, wantsGuard: true, guardForbidden: false, equippedGuardBonus: 0);
    int hpAfterHeld = 50;
    IncomingStrikeResolution heldClawRes = machine.ResolveCreatureStrike(new IncomingStrikeRequest(
        CreatureId: 12,
        StrikerName: "runner#12",
        Attack: new AttackProfile(Accuracy: 100, Power: 10, Type: DamageType.Cutting),
        PlayerDefence: new DefenceProfile(10, new ArmourProfile(0)),
        Roll: CombatRules.MaximumRoll,
        StrikerWorld: new Vector3(0f, 0f, -1.5f),
        PlayerFeetWorld: Vector3.Zero,
        PlayerForward: -Vector3.UnitZ,
        PlayerMaximumHealth: 50,
        PlayerCanBeHit: true,
        StrikerUnarmed: false,
        Heavy: false,
        PushMetres: 0.4f,
        GuardCost: 20f,
        EquippedGuardBonus: 0,
        ApplyPlayerHarm: dmg => { hpAfterHeld -= dmg; return hpAfterHeld; }));
    Check.That(!heldClawRes.Parried && heldClawRes.Landed && hpAfterHeld < 50,
        "held unarmed guard past parry window cannot stonewall claws (#13109)");

    // 2c. Shared HitSteps for melee + #12145 ballistics (including close-range < 2m powder burn) + StrikeLog + MeleeCircle.
    int meleeDmg = 0;
    PlayerHitResolution heavyMelee = machine.ResolvePlayerBlow(new PlayerHitRequest(
        TargetName: "gaunt#20",
        TargetCreatureId: 20,
        Weapon: WeaponCatalog.Cutlass,
        Attack: new AttackProfile(Accuracy: 90, Power: 14, Type: DamageType.Cutting),
        Defence: new DefenceProfile(10, new ArmourProfile(2)),
        Roll: 70,
        FromWorld: Vector3.Zero,
        HitWorld: new Vector3(0f, 1f, -1.8f),
        Aim: -Vector3.UnitZ,
        IsShot: false,
        CanMiss: true,
        IsBystander: false,
        PushMetres: WeaponCatalog.Cutlass.KnockbackMetres,
        Heavy: true,
        TargetReels: WanderingFighting.DefaultCreatureReels,
        ApplyHarm: dmg => { meleeDmg = dmg; return (false, $"hit gaunt#20 for {dmg}"); }));
    Check.That(heavyMelee.Landed && meleeDmg > 0 && heavyMelee.TargetReaction == HitDoes.Stagger && machine.IsCreatureStaggered(20),
        $"heavy melee blow routes through HitSteps, deals damage ({meleeDmg}), and staggers target (#13109)");

    int farShotDmg = 0, closeShotDmg = 0;
    machine.ResolvePlayerBlow(new PlayerHitRequest(
        TargetName: "gaunt#21",
        TargetCreatureId: 21,
        Weapon: WeaponCatalog.FlintlockMusket,
        Attack: new AttackProfile(Accuracy: 95, Power: 20, Type: DamageType.Piercing),
        Defence: new DefenceProfile(10, new ArmourProfile(2)),
        Roll: 70,
        FromWorld: Vector3.Zero,
        HitWorld: new Vector3(0f, 1f, -12f),
        Aim: -Vector3.UnitZ,
        IsShot: true,
        CanMiss: true,
        IsBystander: false,
        PushMetres: 0.6f,
        Heavy: true,
        TargetReels: WanderingFighting.DefaultCreatureReels,
        ApplyHarm: dmg => { farShotDmg = dmg; return (false, $"shot far {dmg}"); }));
    machine.ResolvePlayerBlow(new PlayerHitRequest(
        TargetName: "gaunt#21",
        TargetCreatureId: 21,
        Weapon: WeaponCatalog.FlintlockMusket,
        Attack: new AttackProfile(Accuracy: 95, Power: 20, Type: DamageType.Piercing),
        Defence: new DefenceProfile(10, new ArmourProfile(2)),
        Roll: 70,
        FromWorld: Vector3.Zero,
        HitWorld: new Vector3(0f, 1f, -1.2f),
        Aim: -Vector3.UnitZ,
        IsShot: true,
        CanMiss: true,
        IsBystander: false,
        PushMetres: 0.6f,
        Heavy: true,
        TargetReels: WanderingFighting.DefaultCreatureReels,
        ApplyHarm: dmg => { closeShotDmg = dmg; return (false, $"shot close {dmg}"); }));
    Check.Equal(farShotDmg + (int)WanderingFighting.PowderBurnBonusDamage, closeShotDmg,
        $"#12145 ballistic impact flows through shared HitSteps including close-range powder burn ({farShotDmg} -> {closeShotDmg})");
    Check.That(machine.Log.Last.Count >= 6 && machine.Log.Last.Any(l => l.IsShot) && machine.Log.Last.Any(l => !l.IsShot),
        $"StrikeLog captures both melee and ballistic blows ({machine.Log.Last.Count} logged)");

    // MeleeCircle slot claiming, #12954 closer-attacker handoff & Pressure turn check:
    MeleeTurn firstSlot = machine.ClaimMeleeTurn(101, new Vector3(0f, 0f, -1.6f), 0.4f, Vector3.Zero, 0.35f, 1.8f, inReach: true, step: 1UL, seconds: 0.05f);
    Check.That(firstSlot.Kind is MeleeTurnKind.Slot or MeleeTurnKind.OnItsWay, $"MeleeCircle grants first attacker a slot ({firstSlot.Kind})");
    Check.That(machine.HasCreatureTurn(101, 0.4f, activeOtherStrikes: 0), "Pressure grants attack turn to lone pursuer");

    // #12954 (v0.1.105-dev): when distant attackers claim all 3 slots on a fresh step, an attacker already in reach
    // on that same step takes a slot from a distant holder that has not yet reached the target.
    WanderingFighting handoff = new();
    MeleeTurn far1 = handoff.ClaimMeleeTurn(201, new Vector3(0f, 0f, -6.0f), 0.4f, Vector3.Zero, 0.35f, 1.8f, inReach: false, step: 1UL, seconds: 0.05f);
    MeleeTurn far2 = handoff.ClaimMeleeTurn(202, new Vector3(6.0f, 0f, 0f), 0.4f, Vector3.Zero, 0.35f, 1.8f, inReach: false, step: 1UL, seconds: 0.05f);
    MeleeTurn far3 = handoff.ClaimMeleeTurn(203, new Vector3(-6.0f, 0f, 0f), 0.4f, Vector3.Zero, 0.35f, 1.8f, inReach: false, step: 1UL, seconds: 0.05f);
    MeleeTurn closeInReach = handoff.ClaimMeleeTurn(204, new Vector3(0f, 0f, 1.5f), 0.4f, Vector3.Zero, 0.35f, 1.8f, inReach: true, step: 1UL, seconds: 0.05f);
    Check.That(far1.Kind is MeleeTurnKind.Slot or MeleeTurnKind.OnItsWay
        && far2.Kind is MeleeTurnKind.Slot or MeleeTurnKind.OnItsWay
        && far3.Kind is MeleeTurnKind.Slot or MeleeTurnKind.OnItsWay,
        "three distant attackers initially fill the three melee slots (#12954)");
    Check.That(closeInReach.Kind is MeleeTurnKind.Slot or MeleeTurnKind.OnItsWay,
        $"attacker already in reach takes a melee slot from a distant unarrived holder on the same step ({closeInReach.Kind}, #12954)");

    // #13157 / #13182 / #13194 standalone WanderingFighting save/restore round-trip through FightingStateCodec (stable ActorId threats + HeldHandsState):
    WanderingFighting savedFight = new();
    savedFight.EquipRightImmediate(WeaponCatalog.CutlassId);
    savedFight.EquipOffHandImmediate("lantern");
    Check.That(savedFight.BeginSwing(useStrikes: false), "standalone Cutlass swing starts for save check (#13157)");
    savedFight.Select(WeaponCatalog.HatchetId); // mid-swing swap queued
    savedFight.Step(0.08f);
    ActorId attackerA = new(1001UL);
    ActorId attackerB = new(1002UL);
    ActorId unrelatedC = new(1003UL);
    savedFight.NoticeThreat(1, Vector3.Zero, -Vector3.UnitZ, new Vector3(0f, 0f, -2f), clearSight: true, actorId: attackerA);
    savedFight.NoticeThreat(2, Vector3.Zero, -Vector3.UnitZ, new Vector3(0f, 0f, 4f), clearSight: false, actorId: attackerB);
    FightingSaveSnapshot rawSnap = savedFight.SaveSnapshot();
    FightingStateCodec fightCodec = new(new SaveIdentity(1u, 13182UL));
    FightingSaveSnapshot decodedSnap = fightCodec.Decode(fightCodec.Encode(rawSnap));
    WanderingFighting restoredFight = new();
    FightingRestoreReceipt standaloneReceipt = restoredFight.RestoreSnapshot(decodedSnap, playerKeysReleased: true);
    Check.That(standaloneReceipt.Restored && standaloneReceipt.DroppedAttacks.Count == 0 && standaloneReceipt.DroppedCharges.Count == 0 && standaloneReceipt.DroppedHeld.Count == 0,
        "standalone FightingStateCodec + WanderingFighting.RestoreSnapshot succeeds cleanly (#13157, #13194)");
    Check.Equal(savedFight.Phase, restoredFight.Phase, "standalone mid-swing phase survives save/restore (#13157)");
    Check.Equal(WeaponCatalog.CutlassId, restoredFight.ShownWeapon.Id, "mid-swing Shown weapon survives save/restore (#13194)");
    Check.Equal(WeaponCatalog.HatchetId, restoredFight.Equipped.Id, "mid-swing Requested weapon survives save/restore (#13194)");
    Check.Equal("lantern", restoredFight.Hands.ShownOf(Hands.Left), "off-hand item survives save/restore (#13194)");

    // Missing-item fallback on restore: when saved Hatchet is no longer carried, Restore drops it cleanly and lowers Cutlass toward empty hand!
    WanderingFighting missingItemFight = new();
    FightingRestoreReceipt droppedReceipt = missingItemFight.RestoreSnapshot(decodedSnap, playerKeysReleased: true, hasItem: item => item != WeaponCatalog.HatchetId);
    Check.That(droppedReceipt.DroppedHeld.Contains(WeaponCatalog.HatchetId),
        "HeldHands.Restore reports missing requested item in DroppedHeld (#13194)");
    Check.Equal(WeaponCatalog.CutlassId, missingItemFight.ShownWeapon.Id, "still-carried Shown weapon remains shown before lowering");
    Check.Equal(WeaponCatalog.FistsId, missingItemFight.Equipped.Id, "missing requested item falls back to empty hand / fists (#13194)");
    Check.That(restoredFight.ThreatStateOf(attackerA) is { SinceKnown: < 0.5f },
        "attackerA threat survives save/restore keyed by stable ActorId (#13182 R13182-2)");
    Check.That(restoredFight.ThreatStateOf(attackerB) is { SinceKnown: > 100f },
        "attackerB unseen threat stays distinct from attackerA (#13182 R13182-2)");
    Check.That(restoredFight.ThreatStateOf(unrelatedC) is null,
        "unrelated replacement creature inherits no saved threat when taking old spawn number 1 (#13182 R13182-2)");

    // 3. PlayerInputState reports PrimaryPressed via PlayerControls.
    using (EngineTestHost clickHost = EngineTestHost.Create())
    {
        clickHost.Call(clickEngine =>
        {
            using PlayerInputState input = new(clickEngine);
            ProductInputEvent[] clickEvents =
            [
                default(ProductInputEvent) with { Kind = InputEventKind.PointerButton, Edge = InputEdge.Pressed, PointerButton = PointerButton.Primary },
            ];
            PlayerInputFrame clickFrame = input.Consume(clickEvents, 1f / 60f);
            Check.That(clickFrame.PrimaryPressed, "Primary mouse click sets PrimaryPressed");
            PlayerInputFrame nextFrame = input.Consume([], 1f / 60f);
            Check.That(!nextFrame.PrimaryPressed, "PrimaryPressed is one-shot and clears on the next frame");
        });
    }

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
    // 1. Exhausted status appears on ordinary exertion (no Numbed) and clears on recovery (#11785 R11785-2).
    PlayerUiFacts exhaustedPlayer = new(0, 1.7, 0, 0, 0, true, false) { Stamina = 0, MaximumStamina = 35, Exhausted = true, NumbSeconds = 0 };
    IReadOnlyList<PlayerStatusEffect> exhaustedList = PlayerStatusEffects.Collect(exhaustedPlayer, null, null);
    Check.That(exhaustedList.Any(s => s.Id == "exhausted" && s.Name == "Exhausted" && s.Severity == "warn"),
        "PlayerStatusEffects emits Exhausted when stamina is spent without Numbed");
    PlayerUiFacts recoveredPlayer = exhaustedPlayer with { Stamina = 12, Exhausted = false };
    Check.That(PlayerStatusEffects.Collect(recoveredPlayer, null, null).All(s => s.Id != "exhausted"),
        "Exhausted status clears on stamina recovery");

    // 2. Full representative C# projection decoded strictly via StructuredValueNode Edges/FirstEdge/ChildCount (#11785 R11785-8).
    UiValue projected = BuildRepresentativeProjection();
    using JsonDocument doc = JsonDocument.Parse(UiValueJson.Encode(projected));
    JsonElement root = doc.RootElement;

    // Statuses array edge & child payload verification
    JsonElement statuses = root.GetProperty("statuses");
    Check.Equal(JsonValueKind.Array, statuses.ValueKind, "statuses is a structured JSON array");
    Dictionary<string, JsonElement> byStatus = [];
    foreach (JsonElement item in statuses.EnumerateArray())
    {
        byStatus[item.GetProperty("id").GetString()!] = item;
    }
    Check.That(byStatus.ContainsKey("seized") && byStatus.ContainsKey("exhausted") && byStatus.ContainsKey("spore-mark")
        && byStatus.ContainsKey("lantern-dark") && byStatus.ContainsKey("chill") && byStatus.ContainsKey("wet")
        && byStatus.ContainsKey("hunger") && byStatus.ContainsKey("footing"),
        "structured statuses[] edges carry all active ruin hazard, exhausted, lantern, survival, and footing children");
    Check.Equal("Exhausted", byStatus["exhausted"].GetProperty("name").GetString(), "exhausted child carries display name");

    // Mixed hotbarEntries verification (item, formula, action, technique, empty)
    JsonElement hotbar = root.GetProperty("hotbarEntries");
    Check.Equal(5, hotbar.GetArrayLength(), "hotbarEntries has 5 slots");
    Check.Equal("item", hotbar[0].GetProperty("kind").GetString(), "slot 0 is item");
    Check.Equal("torch", hotbar[0].GetProperty("id").GetString(), "slot 0 item id is torch");
    Check.Equal("formula", hotbar[1].GetProperty("kind").GetString(), "slot 1 is C#-bound formula");
    Check.Equal("spark", hotbar[1].GetProperty("id").GetString(), "slot 1 formula id is spark");
    Check.Equal("action", hotbar[2].GetProperty("kind").GetString(), "slot 2 is C#-bound field action");
    Check.Equal("rest", hotbar[2].GetProperty("id").GetString(), "slot 2 action id is rest");
    Check.Equal("technique", hotbar[3].GetProperty("kind").GetString(), "slot 3 is C#-bound technique");
    Check.Equal("empty", hotbar[4].GetProperty("kind").GetString(), "slot 4 is empty");

    // Structured contextual prompt (town keeper + live DungeonModule entrance & exit copy, #11785 R11785-3, R11785-11)
    JsonElement prompt = root.GetProperty("prompt");
    Check.Equal("talk", prompt.GetProperty("action").GetString(), "prompt action is talk");
    Check.Equal("Talk to Mara", prompt.GetProperty("label").GetString(), "town prompt carries complete C#-owned label");
    Check.Equal("Talk to", prompt.GetProperty("verb").GetString(), "prompt verb owned by C#");
    Check.Equal("Mara", prompt.GetProperty("target").GetString(), "prompt target owned by C#");
    Check.Equal("The Gull's Rest", prompt.GetProperty("detail").GetString(), "prompt detail owned by C#");
    Check.Equal("E", prompt.GetProperty("keyboardKey").GetString(), "prompt keyboard cue owned by C# (#11308)");
    Check.Equal("X", prompt.GetProperty("controllerButton").GetString(), "prompt controller cue owned by C# (#11308)");

    UiValue entranceProjected = ProductUiProjection.Create(null, null, null, null, null, null, null,
        new DungeonUiFacts("outside", 0, "A dungeon entrance is here", true, false, ""));
    using JsonDocument entranceDoc = JsonDocument.Parse(UiValueJson.Encode(entranceProjected));
    JsonElement entrancePrompt = entranceDoc.RootElement.GetProperty("prompt");
    Check.Equal("enter", entrancePrompt.GetProperty("action").GetString(), "cave entrance prompt action is enter");
    Check.Equal("Enter dungeon", entrancePrompt.GetProperty("label").GetString(), "live entrance sentence yields clean Enter dungeon label");
    Check.Equal("E", entrancePrompt.GetProperty("keyboardKey").GetString(), "cave entrance prompt exposes keyboard cue (#11308)");
    Check.Equal("X", entrancePrompt.GetProperty("controllerButton").GetString(), "cave entrance prompt exposes controller cue (#11308)");

    UiValue exitProjected = ProductUiProjection.Create(null, null, null, null, null, null, null,
        new DungeonUiFacts("inside", 1, "The way out is here", false, true, ""));
    using JsonDocument exitDoc = JsonDocument.Parse(UiValueJson.Encode(exitProjected));
    JsonElement exitPrompt = exitDoc.RootElement.GetProperty("prompt");
    Check.Equal("leave", exitPrompt.GetProperty("action").GetString(), "cave exit prompt action is leave");
    Check.Equal("Leave dungeon", exitPrompt.GetProperty("label").GetString(), "live exit sentence yields clean Leave dungeon label");

    // Structured Character Sheet, live attributes & Calendar facts (#11785 R11785-1, R11785-10)
    JsonElement character = root.GetProperty("character");
    Check.Equal(3, character.GetProperty("level").GetInt32(), "character.level projected");
    Check.Equal(340, character.GetProperty("experience").GetInt32(), "character.experience projected");
    Check.Equal(600, character.GetProperty("nextLevelExperience").GetInt32(), "character.nextLevelExperience projected");

    // At level cap (NextLevelExperience == 0), nextLevelExperience is omitted from character projection (#11785 R11785-23)
    UiValue maxLevelProj = ProductUiProjection.Create(
        sceneFacts: null,
        player: new PlayerUiFacts(0, 2, 0, 0, 0, true, false) { Level = CharacterRules.MaximumLevel, Experience = 46501, NextLevelExperience = 0 },
        discovery: null,
        actions: null,
        conditions: null,
        survival: null,
        inventory: null,
        dungeon: null);
    using JsonDocument maxLevelDoc = JsonDocument.Parse(UiValueJson.Encode(maxLevelProj));
    JsonElement maxChar = maxLevelDoc.RootElement.GetProperty("character");
    Check.Equal(CharacterRules.MaximumLevel, maxChar.GetProperty("level").GetInt32(), "max-level character projects level 30");
    Check.Equal(46501, maxChar.GetProperty("experience").GetInt32(), "max-level character projects earned XP");
    Check.That(!maxChar.TryGetProperty("nextLevelExperience", out _), "max-level character omits nextLevelExperience");
    JsonElement attrs = character.GetProperty("attributes");
    Check.Equal(4, attrs.GetArrayLength(), "character.attributes projects all four live attributes");
    Check.Equal("Might", attrs[0].GetProperty("name").GetString(), "first attribute is Might");
    Check.Equal(7, attrs[0].GetProperty("value").GetInt32(), "Might carries live sheet value");
    JsonElement calendar = character.GetProperty("calendar");
    Check.Equal(2, calendar.GetProperty("year").GetInt32(), "character.calendar.year projected");
    Check.Equal("Autumn", calendar.GetProperty("season").GetString(), "character.calendar.season projected");
    Check.Equal(92, calendar.GetProperty("day").GetInt32(), "character.calendar.day projected");

    // Bindable hotbar catalog (#11785 R11785-9)
    JsonElement bindables = root.GetProperty("bindableHotbarEntries");
    Check.That(bindables.GetArrayLength() >= 3, "bindableHotbarEntries advertises C#-owned bind options");

    // Structured monotonic outcomeLog preserving identical consecutive messages (#11785 R11785-7)
    JsonElement outcomeLog = root.GetProperty("outcomeLog");
    Check.Equal(2, outcomeLog.GetArrayLength(), "outcomeLog retains both consecutive identical refusals");
    Check.Equal(1, outcomeLog[0].GetProperty("id").GetInt64(), "first refusal has monotonic id 1");
    Check.Equal(2, outcomeLog[1].GetProperty("id").GetInt64(), "second identical refusal has monotonic id 2");
    Check.Equal(outcomeLog[0].GetProperty("text").GetString(), outcomeLog[1].GetProperty("text").GetString(),
        "identical consecutive outcome texts both survive in outcomeLog");

    // Multi-drop inventory passive outcomes survive together in one InventoryUiFacts publish (#11783 R11783-10)
    InventoryUiFacts multiDrop = new("Meat, Hide", "", "", 5, 120, 0, "picked up 1 hide")
    {
        PassiveOutcomeId = 2,
        PassiveOutcomes =
        [
            new UiOutcomeEntry(1, "picked up 2 meat", "ok"),
            new UiOutcomeEntry(2, "picked up 1 hide", "ok"),
        ],
    };
    Check.Equal(2, multiDrop.PassiveOutcomes!.Count, "multi-drop passive outcome buffer preserves both meat and hide pickups");
    Check.Equal("picked up 2 meat", multiDrop.PassiveOutcomes[0].Text, "first multi-drop pickup is retained");
    Check.Equal("picked up 1 hide", multiDrop.PassiveOutcomes[1].Text, "second multi-drop pickup is retained");

    // Dynamic prompt device and active key follow C# PlayerControls.OnController (#12646)
    Check.Equal("keyboard", root.GetProperty("promptDevice").GetString(), "promptDevice defaults to keyboard");
    Check.Equal("E", root.GetProperty("prompt").GetProperty("activeKey").GetString(), "prompt.activeKey reflects UseKeyLabel");
    Check.Equal("keyboard", root.GetProperty("prompt").GetProperty("device").GetString(), "prompt.device reflects last gameplay device");

    // Compass markers include sled, camp/home, waypoint, AND live 4-field DiscoveryModule POIs (#11783 R11783-3, R11783-7)
    JsonElement compassMarkers = root.GetProperty("compassMarkers");
    HashSet<string> markerKinds = [];
    bool foundCavePoi = false;
    foreach (JsonElement m in compassMarkers.EnumerateArray())
    {
        markerKinds.Add(m.GetProperty("kind").GetString()!);
        if (m.GetProperty("label").GetString() == "Cave mouth") foundCavePoi = true;
    }
    Check.That(markerKinds.Contains("sled") && markerKinds.Contains("camp") && markerKinds.Contains("waypoint") && foundCavePoi,
        "compassMarkers includes sled, camp, waypoint, and 4-field DiscoveryModule cave mouth POI");

    // Radial context carries current place, rest refusal, and undo eligibility (#11783 R11783-5, R11783-15, #12727)
    JsonElement radialCtx = root.GetProperty("radialContext");
    Check.Equal("The Gull's Rest", radialCtx.GetProperty("place").GetString(), "radialContext.place reflects active venue when facing a keeper");
    Check.Equal(false, radialCtx.GetProperty("restAllowed").GetBoolean(), "radialContext.restAllowed reflects hostile proximity");
    Check.Equal("Hostile creature 12 m away", radialCtx.GetProperty("restReason").GetString(), "radialContext.restReason comes from C#");
    Check.That(!radialCtx.TryGetProperty("buildAllowed", out _), "prototype buildAllowed removed from radialContext (#12727)");
    Check.Equal(false, radialCtx.GetProperty("undoAllowed").GetBoolean(), "radialContext.undoAllowed is false when no stamp exists");
    Check.Equal("Nothing to undo.", radialCtx.GetProperty("undoReason").GetString(), "radialContext.undoReason explains empty undo history");

    UiValue undoReadyProjected = ProductUiProjection.Create(
        sceneFacts: null, player: null, discovery: null,
        actions: new ActionUiFacts(1, 0, "wall", "Stone", UndoAllowed: true, UndoReason: string.Empty),
        conditions: null, survival: null, inventory: null, dungeon: null);
    using JsonDocument undoReadyDoc = JsonDocument.Parse(UiValueJson.Encode(undoReadyProjected));
    JsonElement undoReadyRadial = undoReadyDoc.RootElement.GetProperty("radialContext");
    Check.Equal(true, undoReadyRadial.GetProperty("undoAllowed").GetBoolean(), "radialContext.undoAllowed flips true after placement");
    Check.Equal(string.Empty, undoReadyRadial.GetProperty("undoReason").GetString(), "radialContext.undoReason clears when undo is available");

    // C#-owned slotDropRules projection computed from InventorySlots.PlanMove (#11784 R11784-5)
    UiValue dropProjected = ProductUiProjection.Create(
        sceneFacts: null, player: null, discovery: null, actions: null, conditions: null, survival: null,
        inventory: new InventoryUiFacts("4 torch, 2 ration", "0|torch|Torch|4|light;1|ration|Ration|2|food", "", 6, 120, 4, "none")
        {
            HotbarSlots = 9,
            PackSlots = 27,
            SlotDropRules = [new SlotDropRule(0, [1, 2, 3], [2, 3])],
        },
        dungeon: null);
    using JsonDocument dropDoc = JsonDocument.Parse(UiValueJson.Encode(dropProjected));
    JsonElement rule0 = dropDoc.RootElement.GetProperty("slotDropRules").GetProperty("0");
    int[] projMove = [.. rule0.GetProperty("move").EnumerateArray().Select(e => e.GetInt32())];
    int[] projSplit = [.. rule0.GetProperty("split").EnumerateArray().Select(e => e.GetInt32())];
    Check.That(!projMove.Contains(0) && projMove.Contains(1) && projMove.Contains(2), "slotDropRules.move excludes self, allows swap onto slot 1 and move to empty slot 2");
    Check.That(!projSplit.Contains(0) && !projSplit.Contains(1) && projSplit.Contains(2), "slotDropRules.split rejects different-item slot 1 and allows empty slot 2");

    // Separate space (dungeon/cave) suppresses overworld compass targets (#11783 R11783-12)
    UiValue caveProjected = ProductUiProjection.Create(
        sceneFacts: null,
        player: new PlayerUiFacts(0, 2, 0, 45, 0, true, false) { InSeparateSpace = true },
        discovery: new DiscoveryUiFacts(1, 1, 0, 0, 10, 0, 0, 1, 2, 10, "Old Mill", "Old Mill|visited|100|-100"),
        actions: null,
        conditions: null,
        survival: null,
        inventory: null,
        dungeon: new DungeonUiFacts("inside", 1, "", false, false, ""),
        map: new WorldMapUiFacts(false, "12345", 8192, "home|Home Camp|Camp|100|-100|0.1|home", "", 1, "", "idle", "", "", 1, HasWaypoint: true, WaypointX: 100, WaypointZ: -100),
        sled: new SledUiFacts(false, 10, 40, "", 200, "", X: 100, Z: -100));
    using JsonDocument caveDoc = JsonDocument.Parse(UiValueJson.Encode(caveProjected));
    Check.Equal(0, caveDoc.RootElement.GetProperty("compassMarkers").GetArrayLength(),
        "compassMarkers suppresses overworld targets in separate spaces");

    // Sled Cargo transfer outcome projects into UI projection (#11784 R11784-14)
    Check.Equal("The pack is full.", root.GetProperty("sledNotice").GetString(), "sledNotice projects cargo refusal outcome");
    Check.Equal(3, root.GetProperty("sledNoticeSeq").GetInt32(), "sledNoticeSeq projects monotonic transfer sequence");

    // World replacement preparation state projects worldPreparing for input-blocking loading modal (#11784 R11784-20)
    Check.Equal(0, root.GetProperty("worldPreparing").GetInt32(), "worldPreparing is 0 when idle");
    UiValue preparingProj = ProductUiProjection.Create(
        sceneFacts: null,
        player: null,
        discovery: null,
        actions: null,
        conditions: null,
        survival: null,
        inventory: null,
        dungeon: null,
        map: new WorldMapUiFacts(true, "777", 8192, "", "Generating...", 1, "", "idle", "", "", 1, Preparing: true));
    using JsonDocument preparingDoc = JsonDocument.Parse(UiValueJson.Encode(preparingProj));
    Check.Equal(1, preparingDoc.RootElement.GetProperty("worldPreparing").GetInt32(), "worldPreparing is 1 while replacement world generates");

    // Place Light hotbar binding reflects live carried torch count across sled stow/take even when cached ActionUiFacts is stale (#11785 R11785-17)
    ActionUiFacts staleDisabledLight = new(
        Applied: 1,
        Refused: 0,
        Last: "bound",
        Palette: "",
        HotbarBindings: [new HotbarSlotBinding(1, "action", "light", "Place Light", "action", 0, Usable: false, Refusal: "Carrying no torch")]);
    UiValue withPackTorch = ProductUiProjection.Create(
        sceneFacts: null,
        player: null,
        discovery: null,
        actions: staleDisabledLight,
        conditions: null,
        survival: null,
        inventory: new InventoryUiFacts("Torch", "6|torch|Torch|1|light", "", 1, 120, 0, "") { HotbarSlots = 5, PackSlots = 8, Selected = 0 },
        dungeon: null);
    using JsonDocument withTorchDoc = JsonDocument.Parse(UiValueJson.Encode(withPackTorch));
    JsonElement lightWithTorch = withTorchDoc.RootElement.GetProperty("hotbarEntries")[1];
    Check.Equal(true, lightWithTorch.GetProperty("usable").GetBoolean(), "Place Light becomes usable as soon as a torch is carried in pack");
    Check.Equal(string.Empty, lightWithTorch.GetProperty("refusal").GetString(), "Place Light refusal clears when carrying a torch");

    ActionUiFacts staleEnabledLight = new(
        Applied: 1,
        Refused: 0,
        Last: "bound",
        Palette: "",
        HotbarBindings: [new HotbarSlotBinding(1, "action", "light", "Place Light", "action", 0, Usable: true, Refusal: "")]);
    UiValue withoutTorch = ProductUiProjection.Create(
        sceneFacts: null,
        player: null,
        discovery: null,
        actions: staleEnabledLight,
        conditions: null,
        survival: null,
        inventory: new InventoryUiFacts("None", "", "", 0, 120, 0, "") { HotbarSlots = 5, PackSlots = 8, Selected = 0 },
        dungeon: null);
    using JsonDocument noTorchDoc = JsonDocument.Parse(UiValueJson.Encode(withoutTorch));
    JsonElement lightNoTorch = noTorchDoc.RootElement.GetProperty("hotbarEntries")[1];
    Check.Equal(false, lightNoTorch.GetProperty("usable").GetBoolean(), "Place Light disables immediately after stowing the last torch");
    Check.Equal("Carrying no torch", lightNoTorch.GetProperty("refusal").GetString(), "Place Light refusal appears immediately after stowing the last torch");
});

Check.Section("Survival harm sequence emits distinct episodes and restart aligns survival & discovery cursors (#11785 R11785-16, R11785-18)", () =>
{
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        using ProductUiPublisher publisher = new(engine);
        publisher.OpenStream();
        // First drowning episode -> outcome 1; recovery breath republish with same HarmSequence must NOT append.
        publisher.PublishSurvival(new SurvivalUiFacts(100, 0, 10, "drowning", 0, 0, "Clear", true, HarmSequence: 1, AirShowing: true));
        publisher.PublishSurvival(new SurvivalUiFacts(100, 10, 10, "drowning", 0, 0, "Clear", true, HarmSequence: 1, AirShowing: false));
        Check.Equal(1, publisher.CurrentOutcomes.Count, "breath recovery status republish does not duplicate drowning outcome");

        // Verify AirShowing projects cleanly to UI values (#13244): 0 when dry/full, 1 while draining/recovering.
        using (JsonDocument dryDoc = JsonDocument.Parse(UiValueJson.Encode(ProductUiProjection.Create(
            sceneFacts: null,
            player: null,
            discovery: null,
            actions: null,
            conditions: null,
            survival: new SurvivalUiFacts(100, 20, 20, string.Empty, AirShowing: false),
            inventory: null,
            dungeon: null))))
        {
            Check.Equal(0d, dryDoc.RootElement.GetProperty("airShowing").GetDouble(), "dry full air projects airShowing=0 (#13244)");
        }
        using (JsonDocument subDoc = JsonDocument.Parse(UiValueJson.Encode(ProductUiProjection.Create(
            sceneFacts: null,
            player: null,
            discovery: null,
            actions: null,
            conditions: null,
            survival: new SurvivalUiFacts(100, 14.5, 20, string.Empty, AirShowing: true),
            inventory: null,
            dungeon: null))))
        {
            Check.Equal(1d, subDoc.RootElement.GetProperty("airShowing").GetDouble(), "draining/recovering air projects airShowing=1 (#13244)");
            Check.Equal(14.5d, subDoc.RootElement.GetProperty("breath").GetDouble(), "fractional oxygen projects cleanly (#13244)");
        }

        // Second drowning episode in the same session -> HarmSequence advances -> distinct outcome ID!
        publisher.PublishSurvival(new SurvivalUiFacts(100, 0, 10, "drowning", 0, 0, "Clear", true, HarmSequence: 2));
        Check.Equal(2, publisher.CurrentOutcomes.Count, "second drowning episode in same session appends a distinct outcome");
        Check.Equal("drowning", publisher.CurrentOutcomes[1].Text, "second drowning outcome carries cause text");
        Check.That(publisher.CurrentOutcomes[1].Id > publisher.CurrentOutcomes[0].Id, "second drowning episode receives a distinct monotonic outcome ID");

        publisher.PublishDiscovery(new DiscoveryUiFacts(1, 1, 0, 0, 10, 0, 0, 1, 2, 42, "Old Mill, visited", "Old Mill|visited|0|0"));
        Check.Equal(3, publisher.CurrentOutcomes.Count, "pre-restart survival episodes and discovery emit three outcomes");

        // Simulate Restart(): publisher resets outcomes, SurvivalModule clears lastHarm & harmSequence, DiscoveryModule restores journal and aligns cursor.
        publisher.ResetOutcomes();
        publisher.AlignDiscoveryCursor(42);
        publisher.PublishSurvival(new SurvivalUiFacts(100, 10, 10, string.Empty, 0, 0, "Clear", true, HarmSequence: 0));
        publisher.PublishDiscovery(new DiscoveryUiFacts(1, 1, 0, 0, 10, 0, 0, 1, 2, 42, "Old Mill, visited", "Old Mill|visited|0|0"));

        Check.Equal(0, publisher.CurrentOutcomes.Count,
            "post-restart outcomeLog stays empty after cleared survival and restored discovery publish");

        // Now publish a real post-restart drowning hit and a real post-restart discovery.
        publisher.PublishSurvival(new SurvivalUiFacts(100, 0, 10, "drowning", 0, 0, "Clear", true, HarmSequence: 1));
        publisher.PublishDiscovery(new DiscoveryUiFacts(2, 1, 1, 0, 20, 10, 10, 2, 1, 43, "Standing stones, seen", "Standing stones|seen|10|10;Old Mill|visited|0|0"));
        IReadOnlyList<UiOutcomeEntry> postOutcomes = publisher.CurrentOutcomes;
        Check.Equal(2, postOutcomes.Count, "first post-restart harm and discovery both append outcomes");
        Check.Equal("drowning", postOutcomes[0].Text, "post-restart survival harm emits cleanly");
        Check.Equal("Found Standing stones, seen", postOutcomes[1].Text, "post-restart discovery emits cleanly");
        Check.That(postOutcomes[0].Id > 3 && postOutcomes[1].Id > postOutcomes[0].Id, "post-restart outcome IDs stay strictly monotonic");
    });
});

Check.Section("MapCameraRig supports controller orbit (LB + Right Stick) and zoom (LT / RT) (#11784 R11784-13)", () =>
{
    static ProductInputEvent Axis(ControllerAxis axis, float value) => new(
        InputEventKind.ControllerAxis, InputEdge.None, InputDevice.Controller, InputChannel.Axis,
        InputAxis.None, KeyboardControl.None, PointerButton.None, ControllerButton.None, axis,
        InputClearReason.None, InputValueKind.Axis, InputPhase.Axis, InputProvenance.Physical,
        default, default, default, value, 0f, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty,
        ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);
    static ProductInputEvent Btn(ControllerButton button, InputEdge edge) => new(
        InputEventKind.ControllerButton, edge, InputDevice.Controller, InputChannel.Button,
        InputAxis.None, KeyboardControl.None, PointerButton.None, button, ControllerAxis.None,
        InputClearReason.None, InputValueKind.Digital, InputPhase.Pressed, InputProvenance.Physical,
        default, default, default, 0f, 0f, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty,
        ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);
    static ProductInputEvent Clear() => new(
        InputEventKind.Clear, InputEdge.None, InputDevice.Runtime, InputChannel.Clear,
        InputAxis.None, KeyboardControl.None, PointerButton.None, ControllerButton.None, ControllerAxis.None,
        InputClearReason.FocusLoss, InputValueKind.None, InputPhase.None, InputProvenance.Physical,
        default, default, default, 0f, 0f, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty,
        ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        using MapCameraRig rig = new(engine, Vector3.Zero, 4f, 64f, 128f);
        string initialReadout = rig.Readout;
        float initialDistance = rig.Distance;

        // Right Stick alone must NOT orbit camera (it steers the waypoint in WorldMapVoxelView).
        Check.That(!rig.Steer([Axis(ControllerAxis.Axis2, 0.9f), Axis(ControllerAxis.Axis3, -0.7f)]),
            "right stick without LB leaves map camera untouched");
        Check.Equal(initialReadout, rig.Readout, "camera readout unchanged without LB");

        // Holding LB + Right Stick orbits yaw & pitch.
        Check.That(rig.Steer([Btn(ControllerButton.Button4, InputEdge.Pressed)]),
            "LB + tilted right stick orbits map camera");
        Check.That(rig.Readout != initialReadout, "camera yaw/pitch changed under LB + right stick");

        // Releasing LB stops orbit even while stick stays tilted.
        Check.That(!rig.Steer([Btn(ControllerButton.Button4, InputEdge.Released)]),
            "releasing LB stops camera orbit");

        // RT (Button7) zooms in; LT (Button6) zooms out.
        Check.That(rig.Steer([Btn(ControllerButton.Button7, InputEdge.Pressed)]), "RT zooms camera in");
        float zoomedIn = rig.Distance;
        Check.That(zoomedIn < initialDistance, "RT reduces camera distance");
        Check.That(rig.Steer([Btn(ControllerButton.Button7, InputEdge.Released), Btn(ControllerButton.Button6, InputEdge.Pressed)]),
            "LT zooms camera out");
        Check.That(rig.Distance > zoomedIn, "LT increases camera distance");

        // Clear stops all held controller camera controls.
        Check.That(!rig.Steer([Clear()]), "Clear releases held controller zoom and orbit");
    });
});

Check.Section("ExpeditionRoads Inspector.Where / IExplains and TravelDebugModule road commands (#13196)", () =>
{
    EntityStore entities = new();
    entities.Register(EngineComponentTypes.Transform);
    Ledger<object, string> ledger = new(new StubRoadActorMaker());
    ActorId player = ledger.Know(ActorOrigin.Named("player"));
    ActorId trader = ledger.Know(ActorOrigin.Named("trader"));
    StubRoadRosterRules rosterRules = new();
    Roster roster = new(entities, ledger, rosterRules);
    roster.Lived(400d);
    roster.Send(player, Whereabouts.At(new Spot("land", new Vector3(0, 0, 0))));
    roster.Send(trader, Whereabouts.At(new Spot("land", new Vector3(300, 0, 0))));
    roster.Place();

    ExpeditionRoads roads = new(player, ledger, roster, 400d, new ExpeditionRoadsHooks
    {
        ArrivalReady = (_, _) => true,
        DecideContact = _ => MeetingDecision.Offer("Trader ahead."),
    });
    rosterRules.GroundOverride = spot => roads.ResolveGroundOverride(spot);
    rosterRules.DirectedLookup = (who, _, moment) => roads.Journeys.Where(who, moment);

    Road mainRoad = new("king-road", "land", [new(0, 0, 0), new(1000, 0, 0)]);
    Road traderRoad = new("trader-road", "land", [new(300, 0, 0), new(0, 0, 0)]);
    roads.RegisterRoad(mainRoad, new RoadProfile(mainRoad.Name, LegMode.Walk, false, false, false, [new(0, mainRoad.Length, 10d, LegMode.Walk)]));
    roads.RegisterRoad(traderRoad, new RoadProfile(traderRoad.Name, LegMode.Walk, false, false, false, [new(0, traderRoad.Length, 10d, LegMode.Walk)]));
    Journey caravan = roads.Journeys.SetOut("trader-wagon", traderRoad, speed: 10d, trader);
    roads.Ranges.Watch(new RangeWatch("meet-trader",
        RoadSubject.Of("player", roads.Travel, player),
        RoadSubject.Of(caravan.Name, roads.Journeys, caravan.Name, trader),
        range: 16d, kind: "contact", exitRange: 24d));

    Inspector inspector = roads.CreateInspector(id => id == player ? "Player" : "Trader");
    Check.That(inspector.Where!(player) is null, "on foot Inspector.Where falls back to live roster spot");

    Check.That(roads.Travel.SetOut(mainRoad, RoadDirection.Forward, speed: 10d, startMetres: 0) is null, "player sets out on king-road");
    roads.AdvanceTravel(10d); // 100 m along road (still far from trader at 200 m)
    Spot? travellingWhere = inspector.Where!(player);
    Check.That(travellingWhere is Spot s && MathF.Abs(s.Feet.X - 100f) < 1f,
        $"while travelling Inspector.Where reports RoadTravel.Where() ({travellingWhere})");
    string travelLines = string.Join(" | ", inspector.Of(player).Lines.Select(l => l.Line));
    Check.That(travelLines.Contains("king-road", StringComparison.Ordinal),
        $"Inspector.Of(player) explains active road travel ({travelLines})");
    string caravanLines = string.Join(" | ", inspector.Of(trader).Lines.Select(l => l.Line));
    Check.That(caravanLines.Contains("trader-wagon", StringComparison.Ordinal),
        $"Inspector.Of(trader) explains road journey ({caravanLines})");

    // Advance into sighting range -> Inspector explains live RoadSightings; TravelDebugModule exposes craft.travel.sightings (#13245).
    roads.Ranges.Watch(new RangeWatch("sight-trader",
        RoadSubject.Of("player", roads.Travel, player),
        RoadSubject.Of(caravan.Name, roads.Journeys, caravan.Name, trader),
        range: 140d, kind: "sighting", exitRange: 160d));
    roads.RegisterSightingWatch(new SavedSightingWatch(
        "player->trader-wagon", "sight-trader", "player", caravan.Name, CheckEvery: 2d,
        Matter: caravan.Name, ObserverHolder: "player", TargetJourneyName: caravan.Name));

    // Advance into contact -> Inspector explains open RoadMeetings offer and active sighting.
    roads.AdvanceTravel(10d);
    string meetingLines = string.Join(" | ", inspector.Of(player).Lines.Select(l => l.Line));
    Check.That(roads.Meetings.Offer is not null && meetingLines.Contains("trader-wagon", StringComparison.Ordinal),
        $"Inspector.Of(player) explains open RoadMeetings offer ({meetingLines})");
    Check.That(roads.Sightings.IsInSight("player->trader-wagon"),
        "RoadSightings tracks active sighting in sight range");
    Check.That(roads.PlayerSightingsSummary().Contains("You see trader-wagon", StringComparison.Ordinal),
        $"PlayerSightingsSummary reports live sighting from Knowledge ({roads.PlayerSightingsSummary()})");

    // Step down -> Inspector.Where returns null again (live ground).
    Check.That(roads.AcceptMeeting() is null, "accepting meeting starts landing");
    roads.StepLanding();
    Check.That(!roads.IsActive && inspector.Where!(player) is null,
        "after stepping down Inspector.Where switches back to live ground");

    // TravelDebugModule registers craft.travel.routes, craft.travel.refusal, craft.travel.meeting, craft.travel.sightings.
    string lastMeetingArg = "";
    TravelDebugModule travelDebug = new(
        readout: () => roads.Readout(),
        forceEvent: _ => "ok",
        bound: (_, _) => "in",
        plan: (_, _) => "planned",
        planTo: _ => "place",
        routes: () => "routes=2",
        refusal: () => "refusal=none",
        meeting: action => { lastMeetingArg = action; return $"meeting:{action}"; },
        sightings: () => roads.PlayerSightingsSummary());
    Check.Equal("routes=2", travelDebug.Routes(), "craft.travel.routes returns wired route preview summary");
    Check.Equal("refusal=none", travelDebug.Refusal(), "craft.travel.refusal returns wired refusal status");
    Check.Equal("meeting:pass", travelDebug.Meeting("pass"), "craft.travel.meeting passes action through");
    Check.Equal("pass", lastMeetingArg, "craft.travel.meeting invokes callback with chosen action");
    Check.That(travelDebug.Sightings().Contains("trader-wagon", StringComparison.Ordinal),
        $"craft.travel.sightings returns player-known Knowledge summary ({travelDebug.Sightings()})");
    roads.Dispose();
});

Check.Section("RustyWorlds.Questing static check, QuestsDebugModule, HistoryDebugModule, deadline expiry, dispatch loss, save/reload, and Journal notes projection (#13247)", () =>
{
    string tempDir = Directory.CreateTempSubdirectory("craft-obs-quests-").FullName;
    try
    {
        SaveIdentity saveId = new(1, 0x13247001UL);
        double worldSeconds = WorldClock.Start.Seconds;

        // 1. Negative QuestKind.Check verification: unreachable wait, unknown event name, and unreachable end are caught statically.
        QuestKind brokenKind = new(
            "broken-sample",
            ["done", "unreachable-end"],
            [
                new Wait("start", _ => false) { AtFirst = true, On = ["unregistered.event"], Ends = "done" },
                new Wait("orphan", _ => false) { AtFirst = false, On = [QuestEvents.TownTalk] },
            ]);
        IReadOnlyList<string> brokenFaults = QuestKind.Check([brokenKind], QuestEvents.All);
        Check.That(brokenFaults.Any(f => f.Contains("unregistered.event", StringComparison.Ordinal))
            && brokenFaults.Any(f => f.Contains("orphan", StringComparison.Ordinal))
            && brokenFaults.Any(f => f.Contains("unreachable-end", StringComparison.Ordinal)),
            $"QuestKind.Check statically reports missing event, unreachable wait, and unreachable end ({string.Join(" | ", brokenFaults)})");

        // 2. Live QuestsModule + QuestsDebugModule + HistoryDebugModule + save/reload + deadline expiry.
        string questName = string.Empty;
        string dispatchName = string.Empty;
        double deadlineSeconds = 0d;
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = tempDir }))
        {
            host.Call(engine =>
            {
                using ProductStore store = new(engine);
                using ProductUiPublisher ui = new(engine);
                Holdings holdings = new(engine, store, saveId);
                holdings.Start();

                using QuestsModule quests = new(engine, store, saveId, holdings, () => worldSeconds, ui);
                quests.Start();
                Check.Equal(0, quests.CheckKinds().Count, "Wandering's registered QuestKinds pass QuestKind.Check cleanly");

                Meddling meddling = new();
                QuestsDebugModule qDebug = new(() => quests.Quests, () => quests.Clock, QuestsModule.FormatWorldTime, meddling);
                HistoryDebugModule hDebug = new(() => holdings.Histories, QuestsModule.FormatWorldTime);

                DebugCommandResult listRes = qDebug.List();
                Check.That(listRes.Succeeded && listRes.Message.Contains(SilentSignalPost.KindName, StringComparison.Ordinal),
                    $"quests.list reports seeded frontier ask ({listRes.Message})");
                questName = quests.Quests.All.Single().Name;

                DebugCommandResult whyRes = qDebug.Why("silent");
                Check.That(whyRes.Succeeded && whyRes.Message.Contains(SilentSignalPost.WordReachesYou, StringComparison.Ordinal),
                    $"quests.why explains initial wait ({whyRes.Message})");

                Check.That(!meddling.Happened, "meddling starts clean before quests.make");
                DebugCommandResult makeOffer = qDebug.Make("silent", SilentSignalPost.WordReachesYou);
                Check.That(makeOffer.Succeeded && meddling.Happened,
                    $"quests.make advances word-reaches-you and marks Meddling ({makeOffer.Message})");

                DebugCommandResult whyOffered = qDebug.Why("silent");
                string expectedAsker = SilentSignalPost.DefaultAskerHolder(SilentSignalPost.DefaultOriginTownKey, SilentSignalPost.DefaultOriginService);
                Check.That(whyOffered.Succeeded
                    && whyOffered.Message.Contains($"asked for by {expectedAsker}", StringComparison.Ordinal)
                    && whyOffered.Message.Contains("no answer yet", StringComparison.Ordinal),
                    $"quests.why reports native QuestStep.Offers asker and unanswered state ({whyOffered.Message})");

                // Exercise Later via native Quests.Answers and confirm quests.why reports it cleanly.
                Quest activeQuest = quests.Quests.Of(questName)!;
                Check.Equal(null, quests.Quests.Answers(activeQuest, QuestAnswer.Later, quests.Clock.Now), "Quests.Answers accepts Later (#13265)");
                DebugCommandResult whyLater = qDebug.Why("silent");
                Check.That(whyLater.Succeeded && whyLater.Message.Contains("the player will say later", StringComparison.Ordinal),
                    $"quests.why reports native Later answer ({whyLater.Message})");

                DebugCommandResult makeAccept = qDebug.Make("silent", SilentSignalPost.Accepted);
                Check.That(makeAccept.Succeeded && activeQuest.Has(SilentSignalPost.Accepted) && activeQuest.Answer == QuestAnswer.Yes,
                    $"quests.make advances accepted, sets native Yes, and issues dispatch ({makeAccept.Message})");
                DebugCommandResult whyAccepted = qDebug.Why("silent");
                Check.That(whyAccepted.Succeeded
                    && whyAccepted.Message.Contains($"asked for by {expectedAsker}", StringComparison.Ordinal)
                    && whyAccepted.Message.Contains("the player said yes", StringComparison.Ordinal)
                    && !whyAccepted.Message.Contains("They know that it is done", StringComparison.Ordinal),
                    $"quests.why reports native Yes answer and not-yet-known state ({whyAccepted.Message})");

                // Wait.Of isolation check (#13265, R13265-1):
                // 1) Product parameterless NotifyItemMoved() after unrelated unfollowed inventory changes emits ZERO ItemMoved tells
                //    and leaves DispatchLost / DispatchDelivered completely asleep (zero wait evaluations).
                FrontierAskState askState = quests.AskOf(questName)!;
                dispatchName = askState.DispatchName;
                deadlineSeconds = askState.DeadlineSeconds;
                quests.Clock.Look();
                long tellsBeforeUnrelated = quests.ItemMovedTellCount;
                long evalsBeforeUnrelated = quests.DispatchWaitEvaluationCount;
                Check.That(holdings.Change(edit =>
                {
                    holdings.Add(edit, ItemCatalog.Ration, 2);
                    return null;
                }, new Cause("packed", holdings.Provenance.PlayerActor)) is null, "added unrelated unfollowed rations to pack");
                quests.NotifyItemMoved();
                Check.Equal(tellsBeforeUnrelated, quests.ItemMovedTellCount,
                    "parameterless NotifyItemMoved after ordinary unfollowed item add emits zero ItemMoved tells (#13265 R13265-1)");
                Check.Equal(evalsBeforeUnrelated, quests.DispatchWaitEvaluationCount,
                    "ordinary unfollowed item add never wakes DispatchLost or DispatchDelivered (#13265 R13265-1)");

                // 2) Moving a DIFFERENT followed item emits only a scoped tell for that other item; Wait.Of still keeps dispatch waits asleep!
                const string OtherFollowed = "Surveyor brass compass (decoy)";
                Check.That(holdings.AddFollowedItem(ItemCatalog.Compass, OtherFollowed, new Cause("issued", holdings.Provenance.PlayerActor)),
                    "added unrelated followed compass");
                quests.NotifyItemMoved();
                Check.Equal(tellsBeforeUnrelated + 1, quests.ItemMovedTellCount,
                    "parameterless NotifyItemMoved emits one scoped tell for the changed unrelated followed item (#13265 R13265-1)");
                Check.Equal(evalsBeforeUnrelated, quests.DispatchWaitEvaluationCount,
                    "Wait.Of keeps SilentSignalPost dispatch waits asleep when an unrelated followed item changes (#13265 R13265-1)");

                // 3) Direct Tell(ItemMoved, unrelated) vs Tell(ItemMoved, dispatchName) on Quests.Read() Asks bit:
                quests.Quests.Tell(QuestEvents.ItemMoved, "some-other-followed-item");
                QuestState afterUnrelatedTell = quests.Quests.Read().Quests.Single();
                Check.That(!afterUnrelatedTell.Waits.Single(w => w.Name == SilentSignalPost.DispatchLost).Asks,
                    "Wait.Of ignores Quests.Tell(ItemMoved, unrelated-item) on DispatchLost (#13265)");
                quests.Quests.Tell(QuestEvents.ItemMoved, dispatchName);
                QuestState afterMatchingTell = quests.Quests.Read().Quests.Single();
                Check.That(afterMatchingTell.Waits.Single(w => w.Name == SilentSignalPost.DispatchLost).Asks,
                    "Wait.Of wakes DispatchLost on Quests.Tell(ItemMoved, dispatchName) (#13265)");

                DebugCommandResult histList = hDebug.List();
                DebugCommandResult histOf = hDebug.Of(dispatchName);
                DebugCommandResult histLast = hDebug.Last(dispatchName);
                Check.That(histList.Succeeded && histList.Message.Contains(dispatchName, StringComparison.Ordinal),
                    $"history.list reports followed dispatch ({histList.Message})");
                Check.That(histOf.Succeeded && histOf.Message.Contains("entrusted", StringComparison.Ordinal),
                    $"history.of reports entrusted origin ({histOf.Message})");
                Check.That(histLast.Succeeded && histLast.Message.Contains("entrusted", StringComparison.Ordinal),
                    $"history.last reports latest state ({histLast.Message})");

                // JournalNotes UI projection check: emits structured calm prose notes, zero checklist chrome.
                UiValue projected = ProductUiProjection.Create(
                    sceneFacts: null, player: null, discovery: null, actions: null, conditions: null,
                    survival: null, inventory: null, dungeon: null,
                    journalNotes: quests.JournalNotesSnapshot());
                string json = UiValueJson.Encode(projected);
                Check.That(json.Contains("\"journalNotes\"", StringComparison.Ordinal)
                    && json.Contains(dispatchName, StringComparison.Ordinal)
                    && json.Contains("\"settled\":false", StringComparison.Ordinal),
                    $"ProductUiProjection emits journalNotes field notes cleanly ({json})");

                Check.That(holdings.SaveIfUnsaved() && quests.SaveNow(), "saved mid-flight quest and followed dispatch");
                return true;
            });
        }

        // Reload into fresh host over same directory: verify restored quest, deadline, dispatch, and deadline expiry!
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = tempDir }))
        {
            host.Call(engine =>
            {
                using ProductStore store = new(engine);
                using ProductUiPublisher ui = new(engine);
                Holdings holdings = new(engine, store, saveId);
                holdings.Start();
                using QuestsModule quests = new(engine, store, saveId, holdings, () => worldSeconds, ui);
                quests.Start();

                Quest restored = quests.Quests.All.Single();
                string expectedAsker = SilentSignalPost.DefaultAskerHolder(SilentSignalPost.DefaultOriginTownKey, SilentSignalPost.DefaultOriginService);
                Check.That(restored.IsOpen && restored.Has(SilentSignalPost.Accepted)
                    && restored.Asker == expectedAsker && restored.Answer == QuestAnswer.Yes && restored.AnsweredAt is not null
                    && restored.Until(SilentSignalPost.AlmanacPress) is double until && Math.Abs(until - deadlineSeconds) < 1e-6,
                    "reloaded quest keeps native Asker/Answer/AnsweredAt, accepted state, and exact almanac-press deadline (#13265)");
                Check.That(holdings.CarriesFollowed(dispatchName, includeSled: false),
                    "reloaded pack still carries followed sealed dispatch");
                Check.That(quests.JournalNotesSnapshot().Count == 1, "reloaded Journal preserves field note");

                QuestsDebugModule reloadedDebug = new(() => quests.Quests, () => quests.Clock, QuestsModule.FormatWorldTime, new Meddling());
                DebugCommandResult whyReloaded = reloadedDebug.Why("silent");
                Check.That(whyReloaded.Succeeded
                    && whyReloaded.Message.Contains($"asked for by {expectedAsker}", StringComparison.Ordinal)
                    && whyReloaded.Message.Contains("the player said yes", StringComparison.Ordinal),
                    $"reloaded quests.why preserves native asker and answer ({whyReloaded.Message})");

                // Advance clock past almanac press without delivering -> ends cleanly at exact deadline as almanac-printed!
                worldSeconds = deadlineSeconds + 300d;
                quests.SyncClockJump(worldSeconds);
                Check.Equal(SilentSignalPost.EndAlmanacPrinted, restored.End,
                    "passing almanac-press deadline without delivery ends ask as almanac-printed");
                Check.That(restored.EndedAt is double endedAt && Math.Abs(endedAt - deadlineSeconds) < 1e-6,
                    "quest EndedAt records the exact deadline moment, not the jump target");

                // 2b. Full quests.make delivery + WordBroughtHome via Knowledge -> quests.why reports "They know that it is done"!
                holdings.Provenance.ClearHistories();
                quests.Restart();
                QuestsDebugModule settleDebug = new(() => quests.Quests, () => quests.Clock, QuestsModule.FormatWorldTime, new Meddling());
                Check.That(settleDebug.Make("silent", SilentSignalPost.WordReachesYou).Succeeded
                    && settleDebug.Make("silent", SilentSignalPost.Accepted).Succeeded
                    && settleDebug.Make("silent", SilentSignalPost.DispatchDelivered).Succeeded,
                    "advanced ask to DispatchDelivered via quests.make");
                Quest deliveredQuest = quests.Quests.All.Single();
                Check.That(!deliveredQuest.IsKnown, "native Quest.IsKnown is still false before asker learns via Knowledge");
                DebugCommandResult whyDelivered = settleDebug.Why("silent");
                Check.That(whyDelivered.Succeeded && !whyDelivered.Message.Contains("They know that it is done", StringComparison.Ordinal),
                    $"quests.why does not claim asker knows before WordBroughtHome ({whyDelivered.Message})");
                Check.That(settleDebug.Make("silent", SilentSignalPost.WordBroughtHome).Succeeded
                    && deliveredQuest.End == SilentSignalPost.EndSettled && deliveredQuest.IsKnown,
                    "WordBroughtHome records Knowledge on asker, flips IsKnown=true, and ends as settled (#13265)");
                DebugCommandResult whySettled = settleDebug.Why("silent");
                Check.That(whySettled.Succeeded
                    && whySettled.Message.Contains("settled", StringComparison.Ordinal)
                    && whySettled.Message.Contains("They know that it is done", StringComparison.Ordinal),
                    $"quests.why reports native IsKnown ('They know that it is done') after settlement ({whySettled.Message})");

                // 3. Dispatch-lost via actual container destruction (EndContainer) — NO manual NotifyItemMoved (#13247 R13247-3, #13265 Wait.Of)!
                holdings.Provenance.ClearHistories();
                quests.Restart();
                QuestsDebugModule qDebug = new(() => quests.Quests, () => quests.Clock, QuestsModule.FormatWorldTime, new Meddling());
                Check.That(qDebug.Make("silent", SilentSignalPost.WordReachesYou).Succeeded
                    && qDebug.Make("silent", SilentSignalPost.Accepted).Succeeded,
                    "advanced fresh ask to Accepted for container-destruction dispatch-lost check");
                Quest lostQuest = quests.Quests.All.Single();
                string lostDispatch = quests.AskOf(lostQuest.Name)!.DispatchName;
                int lostSlot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == lostDispatch).Slot;

                // Breaking an unrelated chest holding a different followed item MUST NOT affect SilentSignalPost!
                const string UnrelatedItem = "Surveyor brass compass";
                Check.That(holdings.AddFollowedItem(ItemCatalog.Compass, UnrelatedItem, new Cause("issued", holdings.Provenance.PlayerActor)),
                    "added unrelated followed compass to pack");
                int compassSlot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == UnrelatedItem).Slot;
                Container decoyChest = new(new EntityId(0xE_9099UL));
                holdings.Provenance.RegisterContainer(
                    "chest:obs:decoy",
                    decoyChest,
                    "decoy chest",
                    new Spot(HoldingsProvenance.OverworldPlace, Vector3.Zero),
                    FollowedBindingLocation.WorldContainer);
                using (ContainerEdit moveCompass = holdings.Containers.Edit(new Cause(Became.PutIn, holdings.Provenance.PlayerActor)))
                {
                    Check.Equal(1UL, moveCompass.MoveStack(holdings.Pack, decoyChest, InventorySlots.Stack(compassSlot), 1UL, WhenFull.RefuseAll).Moved,
                        "stashed unrelated compass in decoy chest");
                    Check.That(moveCompass.Publish(), "published move into decoy chest");
                }
                holdings.Provenance.EndContainer("chest:obs:decoy", decoyChest, new Cause(Became.BrokenToPieces, holdings.Provenance.PlayerActor));
                Check.That(lostQuest.IsOpen && lostQuest.End is null,
                    "destroying a chest holding only an unrelated followed item leaves SilentSignalPost open (#13265 Wait.Of)");

                Container chest = new(new EntityId(0xE_9100UL));
                holdings.Provenance.RegisterContainer(
                    "chest:obs:1",
                    chest,
                    "placed chest",
                    new Spot(HoldingsProvenance.OverworldPlace, Vector3.Zero),
                    FollowedBindingLocation.WorldContainer);
                using (ContainerEdit moveIntoChest = holdings.Containers.Edit(new Cause(Became.PutIn, holdings.Provenance.PlayerActor)))
                {
                    Check.Equal(1UL, moveIntoChest.MoveStack(holdings.Pack, chest, InventorySlots.Stack(lostSlot), 1UL, WhenFull.RefuseAll).Moved,
                        "stashed accepted dispatch into chest");
                    Check.That(moveIntoChest.Publish(), "published move into chest");
                }
                Check.That(lostQuest.IsOpen && lostQuest.End is null, "stashing dispatch in chest keeps ask open");

                // Ending the container notifies QuestsModule automatically without any manual quests.NotifyItemMoved() call!
                holdings.Provenance.EndContainer("chest:obs:1", chest, new Cause(Became.BrokenToPieces, holdings.Provenance.PlayerActor));
                Check.Equal(SilentSignalPost.EndDispatchLost, lostQuest.End,
                    "EndContainer reaches dispatch-lost immediately WITHOUT manual NotifyItemMoved (R13247-3)");
                Check.That(holdings.Histories.Of(lostDispatch) is { IsOver: true, Last.What: Became.BrokenToPieces },
                    "EndContainer records explicit BrokenToPieces history end");
                Check.That(quests.JournalNotesSnapshot().Single().Settled
                    && !quests.JournalNotesSnapshot().Single().Body.Contains("Carrying", StringComparison.Ordinal),
                    $"journal note settles immediately on container destruction ({quests.JournalNotesSnapshot().Single().Body})");
                return true;
            });
        }

        // 4. R13265-2: Shared Knowledge (WanderingKnowingRules + NoticingStateCodec on SaveManifest.WorldNoticing)
        //    bound via QuestsModule.BindKnowledge across BOTH pre-report and post-report reloads!
        //    (Full CraftSurviveProduct + WanderingNoticingModule wiring is also verified in tests/Actions.)
        string sharedKnowledgeDir = Directory.CreateTempSubdirectory("craft-obs-quests-knowledge-").FullName;
        try
        {
            double sharedClock = WorldClock.Start.Seconds;
            string sharedQuestName = "";
            string sharedAsker = SilentSignalPost.DefaultAskerHolder(SilentSignalPost.DefaultOriginTownKey, SilentSignalPost.DefaultOriginService);
            double sharedDeadline = 0d;

            static (Knowledge Knowledge, ProductSaveSlot<NoticingSaveData> Slot) OpenSharedNoticingKnowledge(
                IEngineContext engine,
                ProductStore store,
                SaveIdentity id)
            {
                ProductSaveSlot<NoticingSaveData> slot = new(
                    engine,
                    store,
                    SaveManifest.WorldNoticing,
                    new NoticingStateCodec(id));
                Knowledge knowledge = new(new StubKnowingRules());
                if (slot.Restore().State is NoticingSaveData loaded)
                    knowledge.Restore(loaded.Knowledge);
                return (knowledge, slot);
            }

            static bool SaveSharedKnowledge(Knowledge knowledge, ProductSaveSlot<NoticingSaveData> slot, double at) =>
                slot.Save(new NoticingSaveData(knowledge.Read(at), new TracesState(0, []), [], 1));

            // Session A: accept, deliver on time through TopicDeliver, pass almanac-press deadline, save shared Noticing + Quests!
            using (EngineTestHost hostA = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = sharedKnowledgeDir }))
            {
                hostA.Call(engine =>
                {
                    using ProductStore store = new(engine);
                    using ProductUiPublisher ui = new(engine);
                    Holdings holdings = new(engine, store, saveId);
                    holdings.Start();
                    (Knowledge sharedKnowledge, ProductSaveSlot<NoticingSaveData> noticingSlot) = OpenSharedNoticingKnowledge(engine, store, saveId);
                    bool noticingUnsaved = false;
                    using QuestsModule quests = new(engine, store, saveId, holdings, () => sharedClock, ui);
                    quests.BindKnowledge(sharedKnowledge, () => noticingUnsaved = true);
                    quests.Start();

                    QuestsDebugModule qDebug = new(() => quests.Quests, () => quests.Clock, QuestsModule.FormatWorldTime, new Meddling());
                    Check.That(qDebug.Make("silent", SilentSignalPost.WordReachesYou).Succeeded
                        && qDebug.Make("silent", SilentSignalPost.Accepted).Succeeded,
                        "Session A advanced ask to Accepted (#13265 R13265-2)");
                    Quest q = quests.Quests.All.Single();
                    sharedQuestName = q.Name;
                    FrontierAskState ask = quests.AskOf(q.Name)!;
                    sharedDeadline = ask.DeadlineSeconds;

                    TownExtraTopic deliverTopic = quests.BuildTownTopics(ask.DestinationTownKey, ask.DestinationTownName, "inn")
                        .Single(t => t.Key == QuestsModule.TopicDeliver);
                    TownExtraTopicOutcome delivered = deliverTopic.Run();
                    Check.That(delivered.Done && q.Has(SilentSignalPost.DispatchDelivered) && !q.IsKnown,
                        "Session A delivered dispatch on time with IsKnown=false before reporting (#13265 R13265-2)");
                    Check.That(noticingUnsaved,
                        "delivery fired BindKnowledge onKnowledgeMutated callback (#13265 R13265-2)");

                    sharedClock = sharedDeadline + 600d;
                    quests.SyncClockJump(sharedClock);
                    Check.That(q.IsOpen && q.End is null, "ask remains open after deadline when delivered on time");
                    Check.That(holdings.SaveIfUnsaved() && quests.SaveIfUnsaved() && SaveSharedKnowledge(sharedKnowledge, noticingSlot, sharedClock),
                        "Session A saved Holdings, Quests, and shared Noticing Knowledge (#13265 R13265-2)");
                    return true;
                });
            }

            // Session B (reload BEFORE reporting): pending TopicReport stays available past deadline; report home & save!
            using (EngineTestHost hostB = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = sharedKnowledgeDir }))
            {
                hostB.Call(engine =>
                {
                    using ProductStore store = new(engine);
                    using ProductUiPublisher ui = new(engine);
                    Holdings holdings = new(engine, store, saveId);
                    holdings.Start();
                    (Knowledge sharedKnowledge, ProductSaveSlot<NoticingSaveData> noticingSlot) = OpenSharedNoticingKnowledge(engine, store, saveId);
                    bool noticingUnsaved = false;
                    using QuestsModule quests = new(engine, store, saveId, holdings, () => sharedClock, ui);
                    quests.BindKnowledge(sharedKnowledge, () => noticingUnsaved = true);
                    quests.Start();

                    Quest restored = quests.Quests.Of(sharedQuestName)!;
                    FrontierAskState ask = quests.AskOf(sharedQuestName)!;
                    Check.That(restored.IsOpen && restored.Has(SilentSignalPost.DispatchDelivered) && !restored.IsKnown,
                        "Session B reload preserves delivered open ask with IsKnown=false before reporting (#13265 R13265-2)");
                    Check.That(sharedKnowledge.GoesBy(SilentSignalPost.PlayerHolderId, sharedQuestName, sharedClock).Goes?.Account.What == SilentSignalPost.WordDeliveredWhat,
                        "Session B reload preserves player's firsthand delivery Knowledge in Noticing save slot (#13265 R13265-2)");

                    TownExtraTopic? pendingReport = quests.BuildTownTopics(ask.OriginTownKey, ask.OriginTownName, ask.OriginService)
                        .SingleOrDefault(t => t.Key == QuestsModule.TopicReport);
                    Check.That(pendingReport is not null && string.IsNullOrEmpty(pendingReport.Reason),
                        "Session B reload still offers pending TopicReport after on-time delivery and past deadline (#13265 R13265-2)");

                    QuestsDebugModule qDebug = new(() => quests.Quests, () => quests.Clock, QuestsModule.FormatWorldTime, new Meddling());
                    DebugCommandResult whyBeforeReport = qDebug.Why("silent");
                    Check.That(whyBeforeReport.Succeeded && !whyBeforeReport.Message.Contains("They know that it is done", StringComparison.Ordinal),
                        $"Session B quests.why does not claim asker knows before reporting ({whyBeforeReport.Message})");

                    TownExtraTopicOutcome reported = pendingReport!.Run();
                    Check.That(reported.Done && restored.End == SilentSignalPost.EndSettled && restored.IsKnown,
                        "Session B TopicReport records Knowledge on asker, flips IsKnown=true, and settles ask (#13265 R13265-2)");
                    Check.That(noticingUnsaved,
                        "Session B TopicReport fired BindKnowledge onKnowledgeMutated callback (#13265 R13265-2)");
                    Check.That(holdings.SaveIfUnsaved() && quests.SaveIfUnsaved() && SaveSharedKnowledge(sharedKnowledge, noticingSlot, sharedClock),
                        "Session B saved settled Quests and updated shared Noticing Knowledge (#13265 R13265-2)");
                    return true;
                });
            }

            // Session C (reload AFTER reporting): restored settled quest retains IsKnown=true & quests.why via shared Noticing!
            using (EngineTestHost hostC = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = sharedKnowledgeDir }))
            {
                hostC.Call(engine =>
                {
                    using ProductStore store = new(engine);
                    using ProductUiPublisher ui = new(engine);
                    Holdings holdings = new(engine, store, saveId);
                    holdings.Start();
                    (Knowledge sharedKnowledge, ProductSaveSlot<NoticingSaveData> _) = OpenSharedNoticingKnowledge(engine, store, saveId);
                    using QuestsModule quests = new(engine, store, saveId, holdings, () => sharedClock, ui);
                    quests.BindKnowledge(sharedKnowledge);
                    quests.Start();

                    Quest restoredSettled = quests.Quests.Of(sharedQuestName)!;
                    Check.Equal(SilentSignalPost.EndSettled, restoredSettled.End,
                        "Session C reload restores settled quest end (#13265 R13265-2)");
                    Check.That(restoredSettled.IsKnown,
                        "Session C reload retains native Quest.IsKnown=true from persisted shared Noticing Knowledge (#13265 R13265-2)");
                    Check.That(sharedKnowledge.GoesBy(sharedAsker, sharedQuestName, sharedClock).Goes is { How: How.Told, From: SilentSignalPost.PlayerHolderId },
                        "Session C reload restores asker's secondhand Knowledge entry (#13265 R13265-2)");

                    QuestsDebugModule qDebug = new(() => quests.Quests, () => quests.Clock, QuestsModule.FormatWorldTime, new Meddling());
                    DebugCommandResult whyRestored = qDebug.Why("silent");
                    Check.That(whyRestored.Succeeded
                        && whyRestored.Message.Contains("settled", StringComparison.Ordinal)
                        && whyRestored.Message.Contains("They know that it is done", StringComparison.Ordinal),
                        $"Session C reloaded quests.why preserves 'They know that it is done' ({whyRestored.Message})");

                    // Negative control: without BindKnowledge on the exact same saved store, IsKnown would be lost!
                    using QuestsModule unboundQuests = new(engine, store, saveId, holdings, () => sharedClock, ui);
                    unboundQuests.Start();
                    Check.That(!unboundQuests.Quests.Of(sharedQuestName)!.IsKnown,
                        "negative control: omitting BindKnowledge loses restored IsKnown on the same save store (#13265 R13265-2)");
                    return true;
                });
            }
        }
        finally
        {
            try { Directory.Delete(sharedKnowledgeDir, recursive: true); } catch { }
        }
    }
    finally
    {
        try { Directory.Delete(tempDir, recursive: true); } catch { }
    }
});

Check.Section("RustyWorlds Inspector, InspectDebugModule, and ChoosingMind explain live decisions and followed history (#13246)", () =>
{
    EntityStore entities = new();
    entities.Register(EngineComponentTypes.Transform);
    Ledger<object, string> ledger = new(new StubRoadActorMaker());
    ActorId player = ledger.Know(ActorOrigin.Named("player"));
    ledger.KnowHerd("collector@obs#0", 1);
    ActorId stalker = ledger.Know(ActorOrigin.Born("collector@obs#0", 0));

    StubRoadRosterRules rosterRules = new();
    Roster roster = new(entities, ledger, rosterRules);
    roster.Send(player, Whereabouts.At(new Spot("land", Vector3.Zero)));
    roster.Send(stalker, Whereabouts.At(new Spot("land", new Vector3(4f, 0f, 0f))));
    roster.Step(0d);
    Check.That(roster.TryGet(stalker, out Actor? stalkerActor) && stalkerActor is not null, "stalker actor wakes on ready ground (#13246)");

    bool inReach = false;
    Dice dice = new(0xCAFEBABEu);
    IReadOnlyList<Choice<bool>> choices =
    [
        new("strike", static (in bool close) => close ? Worth.Of(80f, "quarry within reach") : Worth.Cannot("too far")),
        new("pursue", static (in bool close) => Worth.Of(55f, close ? "already close" : "closing distance")),
    ];
    Chooser<bool> chooser = new(choices, new ChooserValues { Nearly = 1f, Clearly = 1.25f, Every = 0.25f, Answers = 0.2f }, dice);
    ChoosingMind<bool> mind = new(chooser, _ => inReach, (choice, _) => new Wish(Way.After, Pace: 1f, Do: choice.Name, At: player));
    stalkerActor!.Add<IMind>(mind);

    Minds minds = new(ledger, roster, new StubMindRules());
    Inspector inspector = new(
        roster,
        ledger,
        id => id == player ? "player" : "collector#1",
        static s => $"{s:0.0}s",
        () => player,
        [minds]);
    InspectDebugModule inspectDebug = new(() => inspector, () => minds);

    Check.That(inspectDebug.Follow("collector#1").Succeeded, "people.follow attaches to collector#1 (#13246)");
    minds.Step(0.1f);
    string pursueExplain = inspectDebug.Inspect("collector#1").Message;
    Check.That(pursueExplain.Contains("pursue", StringComparison.Ordinal)
        && pursueExplain.Contains("too far", StringComparison.Ordinal),
        $"people.inspect explains chosen pursue and impossible strike reason ({pursueExplain})");

    inReach = true;
    chooser.Happens();
    minds.Step(0.1f);
    string strikeExplain = inspectDebug.Inspect("collector#1").Message;
    Check.That(strikeExplain.Contains("strike", StringComparison.Ordinal)
        && strikeExplain.Contains("quarry within reach", StringComparison.Ordinal)
        && minds.Decided.Count >= 2,
        $"people.inspect explains transition to strike and records followed decisions ({strikeExplain})");

    Check.That(inspectDebug.List().Succeeded && inspectDebug.List().Message.Contains("collector#1", StringComparison.Ordinal),
        "people.list lists awake collector#1 (#13246)");
    Check.That(inspectDebug.Data("collector#1").Succeeded && inspectDebug.Data("collector#1").Message.Contains("collector#1", StringComparison.Ordinal),
        "people.data emits JSON inspection payload (#13246)");
    Check.That(inspectDebug.Follow("off").Succeeded && minds.Followed is null, "people.follow off stops following cleanly (#13246)");
});

Check.Section("View & Feel developer page and ViewDebugModule commands (#13264)", () =>
{
    using EngineTestHost viewHost = EngineTestHost.Create();
    viewHost.Call(engine =>
    {
        using PlayerInputState inputState = new(engine);
        using PlayerCamera playerCamera = new(engine);
        BodyMotion motion = new(amounts: MotionAmounts.Gentle);
        Vector3 eye = new(0f, 1.62f, 0f);
        playerCamera.Create(eye, new LookState(0f, 0f), inputState.FpsInput, update: 1UL);
        playerCamera.Publish(eye, inputState.FpsInput, 0.016d, 2UL);

        ViewDebugModule viewDebug = new(
            () => playerCamera,
            () => inputState,
            () => motion,
            () => eye);

        // 1. view.read JSON + lens/stick/feel commands + invalid-argument refusals.
        DebugCommandResult read = viewDebug.Read();
        Check.That(read.Succeeded, $"view.read succeeds ({read.Message})");
        using (JsonDocument doc = JsonDocument.Parse(read.Message))
        {
            Check.Equal("World", doc.RootElement.GetProperty("focus").GetString(), "view.read reports World focus");
            Check.Equal(0.25d, doc.RootElement.GetProperty("motion").GetProperty("amounts").GetProperty("eyeBob").GetDouble(),
                "view.read reports Gentle eyeBob=0.25");
        }

        Check.That(viewDebug.SetHandLens("55.1").Succeeded && MathF.Abs((playerCamera.DeveloperHandFovOverride ?? 0f) - 55.1f) < 0.01f,
            "view.hand-lens 55.1 sets fixed held-item FOV");
        Check.That(viewDebug.SetHandLens("0").Succeeded && playerCamera.DeveloperHandFovOverride == 0f,
            "view.hand-lens 0 sets follow-world override");
        Check.That(viewDebug.SetHandLens("default").Succeeded && playerCamera.DeveloperHandFovOverride is null,
            "view.hand-lens default clears override");
        Check.That(!viewDebug.SetHandLens("200").Succeeded, "view.hand-lens rejects >= 179");

        Check.That(viewDebug.SetWorldFov("85").Succeeded && playerCamera.DeveloperWorldFovOverride == 85d,
            "view.world-fov 85 sets temporary world FOV override");
        Check.That(viewDebug.SetWorldFov("default").Succeeded && playerCamera.DeveloperWorldFovOverride is null,
            "view.world-fov default clears override");

        Check.That(viewDebug.SetStickHelp("off").Succeeded && !inputState.Stick.Tuning.AssistEnabled,
            "view.stick-help off disables StickControl assistance");
        Check.That(viewDebug.SetStickHelp("on").Succeeded && inputState.Stick.Tuning.AssistEnabled,
            "view.stick-help on enables StickControl assistance");

        Check.That(viewDebug.SetFineAim("on").Succeeded && inputState.FineAimOverride && MathF.Abs(inputState.Stick.Tuning.FineAimTurnScale - 0.45f) < 1e-4f,
            "view.fine-aim on enables 0.45x stick fine-aim slowdown");
        Check.That(viewDebug.SetFineAim("off").Succeeded && !inputState.FineAimOverride && inputState.Stick.Tuning.FineAimTurnScale == 1f,
            "view.fine-aim off restores 1.0x stick turn scale");

        Check.That(viewDebug.SetFeelPreset("off").Succeeded && motion.Amounts.IsZero, "view.feel.preset off zeroes all channels");
        Check.That(viewDebug.SetFeelPreset("strong").Succeeded && motion.Amounts.HitstopScale > 0f, "view.feel.preset strong sets strong channels");
        Check.That(viewDebug.SetFeelAmount("eye", "0.5").Succeeded && MathF.Abs(motion.Amounts.EyeBob - 0.5f) < 1e-4f,
            "view.feel.amount eye 0.5 updates EyeBob independently");
        Check.That(!viewDebug.SetFeelAmount("eye", "1.5").Succeeded, "view.feel.amount rejects > 1");
        Check.That(!viewDebug.SetFeelAmount("bogus", "0.5").Succeeded, "view.feel.amount rejects unknown channel");

        // 2. WanderingDeveloperPages.CreatePages includes "view" ("View & Feel") page with controls & live readout.
        Overlays overlays = new(_ => { }, _ => { });
        Timings timings = new(() => "overworld");
        DeveloperObserveSnapshot obsSnap = new(
            WorldBuilt: true, CameraMode: ObserverCameraMode.Off, Schematic: false, TimeScale: 1d,
            WeatherPreset: "auto", ClockSummary: "Day 1", ObserverSummary: "off",
            ActiveTownSummary: "none", ActiveDebugRoom: "", AutosaveSummary: "idle", Residents: []);
        IReadOnlyList<DeveloperPage> pages = WanderingDeveloperPages.CreatePages(
            overlays, timings, () => obsSnap,
            readViewSnapshot: () =>
            {
                ViewLens lens = playerCamera.Lens(inputState.FpsInput);
                return new DeveloperViewSnapshot(
                    WorldBuilt: true,
                    WorldFovDegrees: lens.WorldFovDegrees,
                    HandFovDegrees: lens.HandFovDegrees,
                    DeveloperHandFovOverride: playerCamera.DeveloperHandFovOverride,
                    CameraMotion: inputState.FpsInput.CameraMotion,
                    AimProgress: lens.AimProgress,
                    Focus: inputState.Focus,
                    MoveStickLatched: inputState.Stick.MoveStickLatched,
                    LookStickLatched: inputState.Stick.LookStickLatched,
                    AssistEnabled: inputState.Stick.Tuning.AssistEnabled,
                    FineAimOverride: inputState.FineAimOverride,
                    Amounts: motion.Amounts,
                    GaitDistance: motion.GaitDistance,
                    LandingCount: motion.LandingCount,
                    CueCount: motion.CueCount,
                    LastOutcome: motion.LastCue?.Outcome.ToString() ?? "none",
                    HitstopRate: motion.HitstopRate,
                    ViewOffset: motion.ViewOffset,
                    RightHand: motion.RightHand,
                    LeftHand: motion.LeftHand);
            });

        DeveloperPage? viewPage = pages.FirstOrDefault(p => p.Name == "view");
        Check.That(viewPage is not null && viewPage.Title == "View & Feel",
            "WanderingDeveloperPages exposes 'view' ('View & Feel') developer page (#13264)");
        WorldsMenuDebugModule menuDebug = new(() => pages);
        DebugCommandResult pageData = menuDebug.Data("view");
        Check.That(pageData.Succeeded
            && pageData.Message.Contains("view.hand-lens 55.1", StringComparison.Ordinal)
            && pageData.Message.Contains("view.stick-help on", StringComparison.Ordinal)
            && pageData.Message.Contains("view.fine-aim on", StringComparison.Ordinal)
            && pageData.Message.Contains("view.feel.preset off", StringComparison.Ordinal)
            && pageData.Message.Contains("view.feel.amount hitstop {value}", StringComparison.Ordinal),
            $"menu.data view renders lens, stick, preset, and all 7 feel slider commands ({pageData.Message})");
    });
});

Check.Section("Uniforms.WitnessedDeed, Knowledge.Hears TellOn, and NoticingStateCodec persistence round-trip (#13273)", () =>
{
    StubKnowingRules knowing = new();
    Knowledge knowledge = new(knowing);
    StubTownUniformRules uniformRules = new();
    Uniforms uniforms = new(knowledge, uniformRules);

    const string witness = "person:witness-1";
    const string absentKeeper = "person:keeper-1";
    const string player = "player";
    const string shopSide = "town/Port Lee/provisioner";
    Spot stallSpot = new("overworld", new Vector3(12f, 10f, -4f));

    // 1. Distinct deeds: "reached for" & "fumbled at" stay non-hostile; "tried to steal" turns town hostile; "returned" resets Neutral.
    Learned? began = uniforms.WitnessedDeed(witness, player, shopSide, at: 100d, intended: true, deed: "reached for", where: stallSpot, happening: 1L);
    Check.That(began is not null && Uniforms.IsDeed(began.Account), "WitnessedDeed writes 'reached for' deed into Knowledge");
    Check.That(uniforms.TakenFor(witness, player, 100d).Attitude != Attitude.Hostile, "'reached for' alone keeps town witness non-hostile");

    Learned? brokeOff = uniforms.WitnessedDeed(witness, player, shopSide, at: 101d, intended: true, deed: "fumbled at", where: stallSpot, happening: 2L);
    Check.That(brokeOff is not null && Uniforms.IsDeed(brokeOff.Account), "WitnessedDeed writes 'fumbled at' deed into Knowledge");
    Check.That(uniforms.TakenFor(witness, player, 101d).Attitude != Attitude.Hostile, "'fumbled at' alone keeps town witness non-hostile");

    Learned? prevented = uniforms.WitnessedDeed(witness, player, shopSide, at: 102d, intended: true, deed: "tried to steal", where: stallSpot, happening: 3L);
    Check.That(prevented is not null && Uniforms.IsDeed(prevented.Account), "WitnessedDeed writes 'tried to steal' deed into Knowledge");
    Check.Equal(Attitude.Hostile, uniforms.TakenFor(witness, player, 102d).Attitude, "'tried to steal' turns town community witness Hostile");

    // 2. TellOn via Knowledge.Hears copies witnessed deeds to absent keeper with How.Told and From = witness.
    List<Learned> witnessDeeds = [];
    knowledge.OfMatter(witness, uniforms.MatterOf(player), 103d, witnessDeeds);
    Check.That(witnessDeeds.Count >= 3, $"witness holds all distinct deeds in Knowledge (count={witnessDeeds.Count})");
    foreach (Learned one in witnessDeeds)
        if (Uniforms.IsDeed(one.Account))
            knowledge.Hears(absentKeeper, witness, one.Account, How.Told, 103d);

    List<Learned> keeperDeeds = [];
    knowledge.OfMatter(absentKeeper, uniforms.MatterOf(player), 103d, keeperDeeds);
    Check.That(keeperDeeds.Any(l => l.How == How.Told && l.From == witness && l.Account.What.Contains("tried to steal", StringComparison.Ordinal)),
        "absent keeper receives 'tried to steal' deed via Knowledge.Hears (How.Told)");

    // 3. Genuine return deed ("returned") restores Attitude.Neutral cleanly.
    Learned? returned = uniforms.WitnessedDeed(witness, player, shopSide, at: 110d, intended: true, deed: "returned", where: stallSpot, happening: 4L);
    Check.That(returned is not null, "WitnessedDeed writes 'returned' deed");
    Check.Equal(Attitude.Neutral, uniforms.TakenFor(witness, player, 110d).Attitude, "'returned' restores Attitude.Neutral");

    // 4. NoticingStateCodec round-trips Knowledge with all Uniforms.WitnessedDeed & Hears records intact!
    SaveIdentity id = new(Seed: 0x13273UL, GeneratorVersion: 1);
    NoticingStateCodec codec = new(id);
    NoticingSaveData saved = new(knowledge.Read(110d), new TracesState(1, []), [], NextHappening: 5L);
    System.Buffers.ArrayBufferWriter<byte> writer = new();
    codec.Encode(in saved, writer);
    NoticingSaveData restored = codec.Decode(writer.WrittenSpan);

    Knowledge restoredKnowledge = new(knowing);
    restoredKnowledge.Restore(restored.Knowledge);
    List<Learned> restoredKeeper = [];
    restoredKnowledge.OfMatter(absentKeeper, uniforms.MatterOf(player), 115d, restoredKeeper);
    Check.That(restoredKeeper.Any(l => l.How == How.Told && l.From == witness && l.Account.What.Contains("tried to steal", StringComparison.Ordinal)),
        "NoticingStateCodec round-trips told witness deeds without loss (#13273)");
});

Check.Section("Locations zero-leak observation across RosterThings, Things.About, Sight, and Inspector (#13416)", () =>
{
    string dir = Directory.CreateTempSubdirectory("obs-13416-").FullName;
    try
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir });
        host.Call(engine =>
        {
            SpatialSession overworld = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            using ProductStore store = new(engine);
            SaveIdentity id = new(GeneratorVersion: 1, Seed: 0x13416UL);

            using EntityStore actorStore = new();
            actorStore.Register(EngineComponentTypes.Transform);
            StubRoadActorMaker maker = new();
            StubRoadRosterRules rosterRules = new();
            Ledger<object, string> ledger = new(maker);
            Roster roster = new(actorStore, ledger, rosterRules, now: 0d);

            Spot departure = new("land", new Vector3(0f, 0f, 0f), 0f);
            ActorId playerId = ledger.Know(ActorOrigin.Named("player"));
            ActorId villagerId = ledger.Know(ActorOrigin.Named("villager"));
            roster.Send(playerId, Whereabouts.At(departure));
            roster.Send(villagerId, Whereabouts.At(new Spot("land", new Vector3(0f, 0f, -2.5f))));
            roster.Place();
            roster.Step(0d);

            WorldLocations worldLocations = new(ledger, roster, playerId, engine, store, id, "land");
            rosterRules.Atlas = worldLocations.Atlas;
            ExpeditionRoads roads = new(playerId, ledger, roster, initialClockSeconds: 0d, place: "land", sharedLocations: worldLocations);

            Road highway = new("high-road", "land", [new Vector3(0f, 0f, 0f), new Vector3(200f, 0f, 0f)]);
            roads.RegisterRoad(highway, new RoadProfile(
                "high-road", LegMode.Walk, false, false, false,
                [new RoadSegmentPace(0d, highway.Length, 2.0, LegMode.Walk)]));

            RustyWorlds.Handling.Things worldThings = new(actorStore, rosterRules, why => throw new InvalidOperationException(why))
            {
                Makes = (_, _) => new Shape(new Extent(new Vector3(-0.35f, 0f, -0.35f), new Vector3(0.35f, 0.7f, 0.35f))),
            };
            string crateId = worldThings.Put("crate", new Spot("land", new Vector3(0f, 0f, -1.4f)));
            worldThings.ComeAll();

            RosterThings rosterThings = new(ledger, roster, playerId, new BodySize(0.35f, 0.35f), (who, _) =>
                new Thing($"actor:{who.Value}", ThingKind.Someone, Vector3.Zero, default) { Name = "villager" })
            {
                Locations = worldLocations.Authority,
            };

            List<Happening> events = [];
            Thing mapPin = new("pin:port-lee", ThingKind.Place, new Vector3(120f, 0f, 0f), new BodySize(0.5f, 2f))
            {
                Name = "Port Lee",
                OnMap = true,
                OnMapOnly = true,
            };
            ObservationSightRules sightRules = new(playerId, worldLocations.Authority, worldThings, rosterThings, events, mapPin);
            Sight sight = new(sightRules, new WalkGround(new Barriers(engine.Spatial, overworld)));
            Inspector inspector = roads.CreateInspector(who => who == playerId ? "player" : "villager");

            // 1. On foot: live resident body sees crate + villager, ShareLiveGround == true, Inspector finds nearest villager.
            Gaze onFootGaze = new(new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
            sight.Look(onFootGaze, roads.Clock.Now);
            Check.That(worldLocations.HasLivePlayerBody, "player has live resident body on foot");
            Check.That(worldLocations.Authority.ShareLiveGround(playerId, villagerId), "ShareLiveGround is true on same overworld ground");
            Check.That(sight.Sees("villager") && sight.Sees(crateId), "Sight sees villager + crate on foot");
            List<Thing> emittedOnFoot = [];
            rosterThings.About(emittedOnFoot);
            worldThings.About(emittedOnFoot, worldLocations.PlayerLocation);
            Check.That(emittedOnFoot.Any(t => t.Name == "villager") && emittedOnFoot.Any(t => t.Id == crateId),
                "RosterThings and Things.About emit villager + crate while resident on foot");
            Check.That(inspector.Find(Inspector.Nearest) is not null, "Inspector.Find(Nearest) finds overworld villager on foot");

            // 2. Set out on map travel (even with an awake bystander left at the departure spot): zero entity, sound, or Inspector leaks!
            Check.That(roads.Travel.SetOut(highway, RoadDirection.Forward, speed: 2.0) is null, "RoadTravel.SetOut begins map travel");
            roads.Travel.Advance(15d);
            // Re-present villager awake at departure spot to prove Locations itself blocks leaks even if an actor stays awake in Roster.
            roster.Send(villagerId, Whereabouts.At(new Spot("land", new Vector3(0f, 0f, -2.5f))));
            roster.Step(roads.Clock.Now);
            Location travellingLoc = worldLocations.PlayerLocation;
            Check.Equal(LocationKind.Travelling, travellingLoc.Kind, "Locations.Of reports Travelling while on map road");
            Check.That(!travellingLoc.HasLiveBody && travellingLoc.IsTravelling, "Locations.HasLiveBody is false while travelling");
            Check.Equal(Presence.Awake, roster.PresenceOf(villagerId), "villager intentionally stays awake at abandoned departure spot");
            Check.That(!worldLocations.Authority.ShareLiveGround(playerId, villagerId), "ShareLiveGround is false while travelling even with awake villager at departure");

            List<Thing> emittedTravelling = [];
            rosterThings.About(emittedTravelling);
            worldThings.About(emittedTravelling, travellingLoc);
            Check.Equal(0, emittedTravelling.Count, "RosterThings and Things.About emit zero physical things while travelling");

            events.Add(new Happening(1, roads.Clock.Now, "bell")
            {
                Who = $"actor:{villagerId.Value}",
                Sound = "a loud dock bell",
                Where = departure.Feet,
                Carries = 50f,
            });
            events.Add(new Happening(2, roads.Clock.Now, "journal-entry") { Who = "player" });
            sight.Look(onFootGaze, roads.Clock.Now);

            Check.Equal(0, sight.InView.Length, "Sight.InView leaks zero overworld things while travelling");
            Check.That(!sight.Known.Any(s => s.Thing.Id == crateId || s.Thing.Name == "villager"),
                "overworld crate and villager are excluded from Sight.Known while travelling");
            Check.That(sight.Known.Any(s => s.Thing.Id == "pin:port-lee"),
                "map-only pin remains visible in Sight.Known while travelling");
            Check.That(!sight.News.Any(n => n.Happening.What == "sound" || n.Happening.What == "bell"),
                "physical sounds near abandoned departure body are suppressed while travelling");
            Check.That(sight.News.Any(n => n.Happening.What == "journal-entry"),
                "direct player happenings still come through Sight.News while travelling");
            Check.That(inspector.Find(Inspector.Nearest) is null && inspector.Find(Inspector.Ahead) is null,
                "Inspector.Find(Nearest/Ahead) return null while travelling");
            Check.That((bool)inspector.Data(playerId)["here"]! == false,
                "Inspector.Data(player)['here'] is false while travelling");

            // 3. Step down back onto live ground -> live observation resumes cleanly!
            Check.That(roads.Travel.StepDown() is null, "RoadTravel.StepDown requests landing crossing");
            roads.Crossings.Step();
            Check.That(!roads.Travel.IsActive && worldLocations.HasLivePlayerBody, "step-down restores live resident body");
            Check.That(worldLocations.Authority.ShareLiveGround(playerId, villagerId),
                $"ShareLiveGround resumes after step-down (player={worldLocations.Of(playerId)}, villager={worldLocations.Of(villagerId)}, presence={roster.PresenceOf(villagerId)}, where={roster.Where(villagerId)})");

            // 4. Enter apart room -> overworld crate & villager do not leak into apart observation!
            TripEnd enteredRoom = worldLocations.CrossIntoApartPlace(
                "room-enter", "debug-room:study", new Spot("debug-room:study", Vector3.Zero),
                returnSpot: departure);
            Check.That(enteredRoom.Arrived, "entered apart room via Crossings");
            List<Thing> emittedInRoom = [];
            rosterThings.About(emittedInRoom);
            worldThings.About(emittedInRoom, worldLocations.PlayerLocation);
            Check.That(!emittedInRoom.Any(t => t.Id == crateId) && !emittedInRoom.Any(t => t.Name == "villager"),
                "apart room leaks zero overworld crates or villagers");
            Check.That(!worldLocations.Authority.ShareLiveGround(playerId, villagerId),
                "ShareLiveGround is false between apart room and overworld villager");
        });
    }
    finally { Directory.Delete(dir, true); }
});

return Check.Finish("Observation");

static UiValue BuildRepresentativeProjection()
{
    PlayerUiFacts player = new(12.5, 1.7, -4.0, 45.0, -5.0, true, false)
    {
        Health = 24,
        MaximumHealth = 30,
        Stamina = 0,
        MaximumStamina = 35,
        Exhausted = true,
        Level = 3,
        Experience = 340,
        NextLevelExperience = 600,
        Might = 7,
        Agility = 6,
        Vitality = 8,
        Will = 5,
        Defeats = 5,
        ItemsCollected = 18,
        SporeMarkSeconds = 12.5,
        SporeMarkShare = 0.5,
        Seized = true,
        SeizedStruggle = 0.4,
        NumbSeconds = 0,
        Footing = "Ice",
    };
    SurvivalUiFacts survival = new(Satiety: 10, Breath: 10, MaximumBreath: 10, LastHarm: "", Wetness: 45, Chill: 70, Weather: "Storm", Sheltered: false, RestRefusal: "Hostile creature 12 m away");
    DungeonUiFacts dungeon = new("outside", 0, "", false, false, "", LanternPhase: "Out");
    InventoryUiFacts inventory = new("Torch", "0|torch|Torch|3|light;5|coat|Oilskin Greatcoat|1|equipment", "", 6, 120, 3, "")
    {
        HotbarSlots = 5,
        PackSlots = 8,
        Selected = 1,
        SlotDropRules =
        [
            new SlotDropRule(0, [1, 2, 3, 4], [1, 2, 3]),
            new SlotDropRule(5, [0, 1, 2, 3, 4], [], EquipSlot: "body"),
        ],
        Equipment =
        [
            new EquippedSlotUiFact("head", "Head", false),
            new EquippedSlotUiFact("body", "Body", false),
            new EquippedSlotUiFact("hands", "Hands", false),
            new EquippedSlotUiFact("feet", "Feet", false),
            new EquippedSlotUiFact("main-hand", "Main hand", true, "blade", "Frontier Blade", WeaponId: "blade", Summary: "Balanced cutting steel.", UnequipTargets: [1, 2, 3]),
            new EquippedSlotUiFact("off-hand", "Off hand", true, "buckler", "Ironbound Buckler", Armour: 5, GuardBonus: 6, Summary: "Compact targe.", UnequipTargets: []),
        ],
        EquipmentSummary = new EquipmentSummaryUiFact(Armour: 5, GuardBonus: 6, Warmth: 0.12, Waterproof: 0.2, WeaponName: "Frontier Blade"),
    };
    SledUiFacts sled = new(true, 10, 40, "torch|Torch|4", 8, "", X: 42.0, Z: -18.0, Notice: "The pack is full.", NoticeSequence: 3);
    WorldMapUiFacts worldMap = new(false, "12345", 8192, "home|Home Camp|Camp|120|-80|0.1|home", "", 1, "", "idle", "", "", 1,
        HasWaypoint: true, WaypointX: -200, WaypointZ: -150, CurrentPlace: "Port Lee");
    ActionUiFacts actions = new(
        Applied: 3,
        Refused: 2,
        Last: "use: the selected slot is empty",
        Palette: "timber,stone",
        HotbarBindings:
        [
            new HotbarSlotBinding(1, "formula", "spark", "Spark", "formula", 0, true, string.Empty),
            new HotbarSlotBinding(2, "action", "rest", "Rest", "action", 0, true, string.Empty),
            new HotbarSlotBinding(3, "technique", "steady", "Steady Footing", "technique", 0, true, string.Empty),
        ],
        Outcomes:
        [
            new UiOutcomeEntry(1, "use: the selected slot is empty", "danger"),
            new UiOutcomeEntry(2, "use: the selected slot is empty", "danger"),
        ],
        BindableEntries:
        [
            new HotbarBindOption("formula", "spark", "Formula: Spark"),
            new HotbarBindOption("action", "rest", "Action: Rest"),
            new HotbarBindOption("technique", "steady", "Technique: Steady Footing"),
        ]);
    ConditionsUiFacts conditions = new("Day 92, 16:40", 0.72, false, "normal", "gentle,normal,harsh", Day: 92, Year: 2, Season: "Autumn");
    DiscoveryUiFacts discovery = new(14, 6, 8, 0, 120, 0, 0, 0, 0, 10, "Old Mill", "Cave mouth|visited|80|-40;Standing stones|seen|-60|95");
    TownUiFacts town = new(false, "", "", "0", null, "Mara at The Gull's Rest", PromptSpeaker: "Mara", PromptPlace: "The Gull's Rest");

    return ProductUiProjection.Create(
        sceneFacts: null,
        player: player,
        discovery: discovery,
        actions: actions,
        conditions: conditions,
        survival: survival,
        inventory: inventory,
        dungeon: dungeon,
        map: worldMap,
        sled: sled,
        town: town);
}

/// <summary>Decodes a <see cref="UiValue"/> strictly by following its root, edges, and child slices to JSON.</summary>
static class UiValueJson
{
    internal static string Encode(UiValue value)
    {
        using MemoryStream ms = new();
        using Utf8JsonWriter writer = new(ms);
        WriteNode(writer, value.Nodes.Span, value.Edges.Span, value.Utf8.Span, value.Root);
        writer.Flush();
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteNode(
        Utf8JsonWriter writer,
        ReadOnlySpan<StructuredValueNode> nodes,
        ReadOnlySpan<uint> edges,
        ReadOnlySpan<byte> utf8,
        uint index)
    {
        StructuredValueNode node = nodes[checked((int)index)];
        switch (node.Kind)
        {
            case StructuredValueKind.Null:
                writer.WriteNullValue();
                break;
            case StructuredValueKind.Bool:
                writer.WriteBooleanValue(node.BoolValue != 0);
                break;
            case StructuredValueKind.Number:
                writer.WriteNumberValue(node.NumberValue);
                break;
            case StructuredValueKind.String:
                writer.WriteStringValue(Encoding.UTF8.GetString(utf8.Slice((int)node.TextOffset, (int)node.TextLen)));
                break;
            case StructuredValueKind.Array:
                writer.WriteStartArray();
                for (uint i = 0; i < node.ChildCount; i++)
                {
                    uint child = edges[checked((int)(node.FirstEdge + i))];
                    WriteNode(writer, nodes, edges, utf8, child);
                }
                writer.WriteEndArray();
                break;
            case StructuredValueKind.Object:
                writer.WriteStartObject();
                for (uint i = 0; i < node.ChildCount; i++)
                {
                    uint child = edges[checked((int)(node.FirstEdge + i))];
                    StructuredValueNode childNode = nodes[checked((int)child)];
                    string key = Encoding.UTF8.GetString(utf8.Slice((int)childNode.KeyOffset, (int)childNode.KeyLen));
                    writer.WritePropertyName(key);
                    WriteNode(writer, nodes, edges, utf8, child);
                }
                writer.WriteEndObject();
                break;
            default:
                throw new InvalidOperationException($"Unsupported StructuredValueKind: {node.Kind}");
        }
    }
}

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

sealed class TestOverlay(string name, string shows, Action<Drawing> draw, Action? onOff = null) : IOverlay
{
    public string Name { get; } = name;
    public string Shows { get; } = shows;
    public void Draw(Drawing on) => draw(on);
    public void Off() => onOff?.Invoke();
}

sealed class StubKnowingRules : IKnowingRules
{
    public double Lasts(string holder, Learned learned) =>
        string.Equals(learned.Account.What, SilentSignalPost.WordDeliveredWhat, StringComparison.Ordinal)
            ? double.PositiveInfinity
            : 3600d;
    public Sure Trusts(string holder, string from, Account account, How how) => Sure.Fairly;
    public int Most(string holder) => 30;
    public float Weighs(string holder, Learned learned) => 1f;
    public float Moves(Account account) => 0f;
    public float Blurs(Account account) => 10f;
    public string Name(string id) => id;
    public string Time(double at) => "00:00:00";
    public string Say(Account account) => account.What;
}

sealed class StubNoticingRules : INoticingRules
{
    public ReadOnlyMemory<LightDescriptor> Lights => ReadOnlyMemory<LightDescriptor>.Empty;
    public void Watchers(List<Watcher> watchers) { }
    public void Subjects(List<Subject> subjects) { }
    public float Lit(in Subject subject, float luminance) => 1f;
    public bool Minds(in Watcher watcher, in Subject subject) => false;
    public void Sees(in Watcher watcher, in Subject subject, float metres, Influences influences) { }
    public void Hears(in Watcher watcher, in Sound sound, float metres, Influences influences) { }
    public Account Knows(in Watcher watcher, in Subject subject, double at) => new("test", "seen");
    public Account Saw(in Watcher watcher, in Subject subject, Account act, bool known) => act;
    public Spot? SpotOf(in Thing thing) => null;
    public float? Round(Vector3 from, Vector3 to, float within) => null;
    public Taking By(string watcher) => new();
}

sealed class StubRoadActorMaker : IActorMaker<object, string>
{
    public void Make(ActorId who, Actor actor, ActorOrigin origin, object? kept, string? notes)
    {
        actor.Add(new Body(new BodySize(0.4f, 1.8f)));
    }

    public object? Read(ActorId who, Actor actor, ActorOrigin origin) => null;
}

sealed class StubRoadRosterRules : IRosterRules
{
    internal Atlas? Atlas { get; set; }
    internal Func<Spot, Ground?>? GroundOverride { get; set; }
    internal Func<ActorId, string, double, Spot?>? DirectedLookup { get; set; }

    public Ground GroundAt(in Spot spot) => GroundOverride?.Invoke(spot) ?? Ground.Ready;
    public bool Together(string place, string other) =>
        Atlas is not null && Atlas.Find(place) is not null && Atlas.Find(other) is not null
            ? Atlas.Together(place, other)
            : string.Equals(place, other, StringComparison.Ordinal);
    public Spot Innermost(in Spot at) =>
        Atlas is not null && Atlas.Find(at.Place) is not null ? Atlas.Innermost(at) : at;
    public bool Within(string place, string around) =>
        Atlas is not null && Atlas.Find(place) is not null && Atlas.Find(around) is not null
            ? Atlas.Within(place, around)
            : Together(place, around);
    public Spot? Room(ActorId who, in Spot near, BodySize body) => near;
    public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
    public Spot? Directed(ActorId who, string director, double moment) => DirectedLookup?.Invoke(who, director, moment);
}

sealed class ObservationSightRules(
    ActorId player,
    Locations locations,
    RustyWorlds.Handling.Things worldThings,
    RosterThings rosterThings,
    List<Happening> events,
    Thing mapPin) : ISightRules
{
    public string Self => "player";
    public bool HasLiveBody => locations.HasLiveBody(player);

    public void About(List<Thing> into)
    {
        into.Add(mapPin);
        Location here = locations.Of(player);
        worldThings.About(into, here);
        rosterThings.About(into);
    }

    public Vector3? BeginningOf(string place) => locations.IsResidentOn(player, place) ? Vector3.Zero : null;

    public void HappenedSince(long number, List<Happening> happenings)
    {
        foreach (Happening one in events)
            if (one.Number > number) happenings.Add(one);
    }
}

sealed class StubMindRules : IMindRules
{
    public void Sense(ActorId who, Actor actor, List<Seen> others) { }
    public void Carry(ActorId who, Actor actor, in Wish wish, float seconds) { }
}

sealed class StubTownUniformRules : IUniformRules
{
    public UniformPiece? PieceOf(in RustyWorlds.Handling.Lot lot) => null;
    public IReadOnlyList<RustyWorlds.Handling.Worn> WornBy(string subject) => [];
    public string? TrueSideOf(string subject) => subject.StartsWith("person:", StringComparison.Ordinal) ? "town/Port Lee" : null;
    public Attitude Between(string side, string other) =>
        side.StartsWith("town/Port Lee", StringComparison.Ordinal) && other.StartsWith("town/Port Lee", StringComparison.Ordinal)
            ? Attitude.Friendly
            : Attitude.Neutral;
    public string SideName(string side) => side;
    public Attitude? AgainstDeed(string watcher, string? watcherSide, string victimSide, ReadOnlySpan<char> deed)
    {
        if (deed.SequenceEqual("returned")) return Attitude.Neutral;
        if (deed.SequenceEqual("reached for") || deed.SequenceEqual("fumbled at")) return null;
        return watcherSide is not null && Between(watcherSide, victimSide) == Attitude.Friendly ? Attitude.Hostile : null;
    }
}
