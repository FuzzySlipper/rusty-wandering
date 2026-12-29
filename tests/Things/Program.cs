using System.Numerics;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Testing;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Developing;
using RustyWorlds.Handling;
using RustyWorlds.Walking;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

// Focused managed verification for Bucket B1 (#13108): Rusty Worlds Things
// (swinging doors + WorldBarriers + crowd blocking, OpensFrom one-way tower gates,
// partial supply & tower caches, wall-safe merging ground drop bags with origin rebase,
// unified E prompt / hold-for-list / dynamic interactables, and SaveManifest.WorldThings persistence).

const ulong Seed = 0x7468_696E_6773_0001UL;
SaveIdentity identity = new(TerrainGeneratorContract.CurrentVersion, Seed);

static ProductStep MakeStep(long index, double dt = 0.1d) =>
    new(index, 1u, dt);

static (EngineTestHost Host, SpatialSession Session, ProductStore Store, WorldFrame Frame, Holdings Holdings, WorldBarriers Barriers, WorldThingsModule Things, List<string> Notices, List<string> Refusals)
    CreateRig(string folder, SaveIdentity id)
{
    EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = folder });
    SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
    ProductStore store = new(host.Engine);
    WorldFrame frame = new();
    Holdings holdings = new(host.Engine, store, id);
    holdings.Start();
    WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
    List<string> notices = [];
    List<string> refusals = [];
    WorldThingsModule things = new(
        host.Engine,
        store,
        id,
        holdings,
        barriers,
        frame,
        groundAt: (_, _) => 0d,
        inSeparateSpace: () => false,
        onNotice: notices.Add)
    {
        OnRefused = refusals.Add,
    };
    things.Start();
    return (host, session, store, frame, holdings, barriers, things, notices, refusals);
}

static string TempFolder(string tag)
{
    string dir = Path.Combine(Path.GetTempPath(), $"rw-things-{tag}-{Guid.NewGuid():N}");
    Directory.CreateDirectory(dir);
    return dir;
}

// 1. Swinging doors, WorldBarriers (sight/blow/hand), CharacterObstacles, and crowd blocking.
Check.Section("Swinging doors block sight/blow/hand and crowd standing in doorway holds shut (#13108)", () =>
{
    string dir = TempFolder("doors");
    try
    {
        (EngineTestHost host, SpatialSession session, ProductStore store, WorldFrame frame, Holdings holdings, WorldBarriers barriers, WorldThingsModule things, List<string> notices, _) = CreateRig(dir, identity);
        using (host)
        using (store)
        using (things)
        {
            BuildPieceSet pieces = new();
            PlacedPiece doorway = new(PieceKind.Doorway, PieceMaterial.Timber, 0, 0, -2, Turn: 0);
            pieces.Add(doorway);
            BlockEntityIndex blockEntities = new();
            blockEntities.Place(BlockEntityKind.Door, new VoxelAddress(6, 0, -2), 0);

            things.SyncBuiltStructures(pieces, blockEntities);
            Check.Equal(2, things.DoorCount, "synced piece doorway and block door into Things");
            Check.Equal(2, barriers.Closed.All.Count, "both newly synced doors start shut and close the way");
            Check.Equal(2, barriers.ObstaclesFor(session).Length, "both shut doors publish CharacterObstacles for locomotion");
            Check.That(barriers.ObstaclesFor(session).Span[0].Entity >= ProductIds.WorldDoorObstacleBase, "door obstacle id uses reserved WorldDoorObstacleBase");

            Vector3 frontSide = new(0f, 1.2f, 0f);
            Vector3 backSide = new(0f, 1.2f, -4f);
            Check.That(barriers.Stops(Reaching.Hand, frontSide, backSide), "shut door stops Hand reach across doorway");
            Check.That(barriers.Stops(Reaching.Blow, frontSide, backSide), "shut door stops Blow reach across doorway");
            Check.That(barriers.Stops(Reaching.Look, frontSide, backSide), "shut door stops Look sight across doorway");

            // Aim at the piece door from (0, 1.62, 0) looking along -Z and press E.
            Vector3 eye = new(0f, 1.62f, 0f);
            Vector3 forward = -Vector3.UnitZ;
            things.RefreshGaze(eye, forward);
            Check.That(things.CurrentPrompt is not null && things.CurrentPrompt.Label == "Open door",
                $"aiming at shut door offers 'Open door' (got '{things.CurrentPrompt?.Label ?? "null"}')");

            (bool acted, _) = things.StepUseKey(true, 0.05f, eye, forward);
            Check.That(acted, "pressing E on shut single-use door opens immediately");
            things.StepUseKey(false, 0.05f, eye, forward);

            // Advance swing to full open.
            for (int i = 1; i <= 10; i++)
                things.Update(MakeStep(i, 0.1d));

            Check.Equal(1, barriers.Closed.All.Count, "opening piece door removes it from ClosedWays while block door remains shut");
            Check.Equal(1, barriers.ObstaclesFor(session).Length, "opening piece door clears its CharacterObstacle");
            Check.That(!barriers.Stops(Reaching.Hand, frontSide, backSide), "open door lets Hand reach through");
            Check.That(!barriers.Stops(Reaching.Look, frontSide, backSide), "open door lets Look sight through");

            AppearanceFact[] facts = things.AppearanceFacts();
            Check.Equal(2, facts.Length, "both swinging door leaves publish AppearanceFacts");

            // Crowd at door: stand an actor right inside the doorway and try to shut the door.
            ActorId guard = things.RegisterBlockingActor("door-guard", new Vector3(0f, 0f, -2f));
            things.Update(MakeStep(11, 0.05d));
            things.RefreshGaze(eye, forward);
            Check.That(things.CurrentPrompt is not null && things.CurrentPrompt.Label == "Shut door",
                $"aiming at open door offers 'Shut door' (got '{things.CurrentPrompt?.Label ?? "null"}')");

            notices.Clear();
            things.StepUseKey(true, 0.05f, eye, forward);
            things.StepUseKey(false, 0.05f, eye, forward);
            for (int i = 12; i <= 16; i++)
                things.Update(MakeStep(i, 0.1d));

            Check.That(!barriers.Stops(Reaching.Hand, frontSide, backSide), "door held open while an actor stands in the doorway");
            Check.That(notices.Any(n => n.Contains("in the way", StringComparison.OrdinalIgnoreCase)),
                "blocked shutting door notices 'Something is in the way.'");

            // Move the actor clear and let the waiting door finish shutting.
            things.MoveBlockingActor(guard, new Vector3(0f, 0f, 4f));
            for (int i = 17; i <= 26; i++)
                things.Update(MakeStep(i, 0.1d));

            Check.That(barriers.Stops(Reaching.Hand, frontSide, backSide), "door finishes shutting once the doorway clears");
            Check.Equal(2, barriers.Closed.All.Count, "shut door restores ClosedWays barrier");
            _ = frame;
            _ = holdings;
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 2. One-way tower gate (OpensFrom): outside refuses, inside opens once and for good, persists across reload.
Check.Section("One-way tower gate refuses outside, opens from inside, and persists across reload (#13108)", () =>
{
    string dir = TempFolder("gate");
    try
    {
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
            List<string> refusals = [];
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => false)
            {
                OnRefused = refusals.Add,
            };
            things.Start();

            // Gate at (0, 1.5, -2) with yaw 0 and inside normal pointing toward -Z (inside is z < -2, outside is z > -2).
            things.RegisterTowerGate("door:tower:7", 0d, 1.5d, -2d, 0f, 2.0f, 3.0f, -Vector3.UnitZ);
            Check.That(barriers.Stops(Reaching.Hand, new Vector3(0f, 1.2f, 0f), new Vector3(0f, 1.2f, -4f)), "shut tower gate blocks passage");

            // Try from OUTSIDE (z = 0 looking toward -Z).
            Vector3 outsideEye = new(0f, 1.62f, 0f);
            things.RefreshGaze(outsideEye, -Vector3.UnitZ);
            Check.That(things.CurrentPrompt is not null && things.CurrentPrompt.Refusal == TowerGates.OutsideGateRefusal,
                $"outside prompt exposes refusal '{TowerGates.OutsideGateRefusal}' (got '{things.CurrentPrompt?.Refusal ?? "null"}')");
            (_, string? outsideOutcome) = things.StepUseKey(true, 0.05f, outsideEye, -Vector3.UnitZ);
            things.StepUseKey(false, 0.05f, outsideEye, -Vector3.UnitZ);
            Check.Equal(TowerGates.OutsideGateRefusal, outsideOutcome, "outside press returns OutsideGateRefusal");
            Check.That(refusals.Count >= 1, "outside press triggers OnRefused cue");
            Check.That(barriers.Stops(Reaching.Hand, new Vector3(0f, 1.2f, 0f), new Vector3(0f, 1.2f, -4f)), "gate stays shut after outside refusal");

            // Move to INSIDE (z = -4 looking toward +Z).
            Vector3 insideEye = new(0f, 1.62f, -4f);
            things.RefreshGaze(insideEye, Vector3.UnitZ);
            Check.That(things.CurrentPrompt is not null && string.IsNullOrEmpty(things.CurrentPrompt.Refusal),
                $"inside prompt has no refusal (got '{things.CurrentPrompt?.Refusal}')");
            things.StepUseKey(true, 0.05f, insideEye, Vector3.UnitZ);
            things.StepUseKey(false, 0.05f, insideEye, Vector3.UnitZ);
            for (int i = 1; i <= 10; i++)
                things.Update(MakeStep(i, 0.1d));

            Check.That(!barriers.Stops(Reaching.Hand, new Vector3(0f, 1.2f, 0f), new Vector3(0f, 1.2f, -4f)), "inside press opens one-way tower gate");
            Check.That(things.SaveNow(), "saving open tower gate succeeds");
        }

        // Reload in a fresh host + WorldThingsModule over the same folder.
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession session2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => session2, () => session2, host2.Engine.Audio);
            using WorldThingsModule things2 = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, (_, _) => 0d, () => false);
            things2.Start();
            things2.RegisterTowerGate("door:tower:7", 0d, 1.5d, -2d, 0f, 2.0f, 3.0f, -Vector3.UnitZ);

            Check.That(!barriers2.Stops(Reaching.Hand, new Vector3(0f, 1.2f, 0f), new Vector3(0f, 1.2f, -4f)),
                "reloaded tower gate starts open and keeps barrier clear");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 3. Partial POI supply cache overflow persists across reload; empty cache stays in world.
Check.Section("Partial POI supply cache leaves overflow, persists across reload, and stays when empty (#13108)", () =>
{
    string dir = TempFolder("cache");
    try
    {
        PoiSite site = new(0, 0, PoiKind.Ruin, 0, -2, 0, 2, 0, 0);
        int takenFirst;
        int remainingFirst;
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            // Fill pack leaving room for only ~4 carry load so a 6-Ration cache splits partially!
            holdings.StartOver();
            ulong freeLoad = ItemCatalog.CarryLimit > holdings.PackLoad ? ItemCatalog.CarryLimit - holdings.PackLoad : 0UL;
            int fillerCount = (int)(freeLoad > 4UL ? (freeLoad - 4UL) / Math.Max(1UL, ItemCatalog.Hide.CarryCost) : 0UL);
            if (fillerCount > 0)
            {
                using ContainerEdit fill = holdings.Containers.Edit();
                holdings.Add(fill, ItemCatalog.Hide, fillerCount, whenFull: WhenFull.MoveWhatFits);
                fill.Publish();
            }
            holdings.SaveIfUnsaved();

            WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => false);
            things.Start();

            // Cache has 6 Rations (weight 2 each = 12 load): only 2 fit into 4 free load, leaving 4 behind!
            PartialTransferOutcome outcome = things.ReceivePoiCache(site, [new ItemCount(ItemCatalog.Ration, 6)]);
            takenFirst = outcome.TakenItems;
            remainingFirst = outcome.RemainingItems;
            Check.That(takenFirst > 0 && remainingFirst > 0, $"partial cache take took {takenFirst} and left {remainingFirst}");
            Check.Equal(6, takenFirst + remainingFirst, "no items lost or duplicated on partial cache take");
            Check.Equal(1, things.ContainerCount, "POI cache persists in world containers");
        }

        // Reload in a fresh session, drop stones to make room, and finish taking from the persisted cache.
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession session2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => session2, () => session2, host2.Engine.Audio);
            using WorldThingsModule things2 = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, (_, _) => 0d, () => false);
            things2.Start();

            Check.Equal(1, things2.ContainerCount, "partial POI cache restored after reload");
            string cacheId = WorldThingsModule.PoiCacheId(site);
            string inspect = things2.UseThing(cacheId, WorldThingsModule.InspectVerb.Name);
            Check.That(inspect.Contains($"{remainingFirst} {ItemCatalog.Ration.Name}", StringComparison.Ordinal),
                $"reloaded cache still holds exact overflow ({inspect})");

            // Free pack space and take remaining items.
            holdings2.StartOver();
            int rationsBefore = holdings2.Held().Where(s => s.Item == ItemCatalog.Ration).Sum(s => s.Count);
            string takeAll = things2.UseThing(cacheId, WorldThingsModule.TakeVerb.Name);
            int rationsAfter = holdings2.Held().Where(s => s.Item == ItemCatalog.Ration).Sum(s => s.Count);
            Check.Equal(rationsBefore + remainingFirst, rationsAfter, "second take moves exact remainder into pack");
            Check.Equal(1, things2.ContainerCount, "empty POI cache remains in world (not removed like a loose bag)");
            Check.That(takeAll.Contains("Took", StringComparison.Ordinal), $"take reports summary ({takeAll})");

            things2.RefreshGaze(new Vector3(0f, 1.62f, 0f), Vector3.Normalize(new Vector3(0f, -1.2f, -2f)));
            Check.That(things2.CurrentPrompt is not null && things2.CurrentPrompt.Label.Contains("empty", StringComparison.OrdinalIgnoreCase),
                $"empty cache prompt notes empty state (got '{things2.CurrentPrompt?.Label ?? "null"}')");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 4. Ground drop bags: wall-safe drop, 0.6 m merge, floating-origin rebase, hold-for-list, reload, auto-remove on empty.
Check.Section("Ground drop bags respect walls, merge nearby, survive origin rebase & reload, and vanish when empty (#13108)", () =>
{
    string dir = TempFolder("bags");
    try
    {
        string bagId;
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            holdings.StartOver();
            WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => false);
            things.Start();

            // Place a shut door 0.35 m ahead of (0,0,0) along -Z so dropping forward hits the door barrier and falls back to feet!
            BuildPieceSet pieces = new();
            pieces.Add(new PlacedPiece(PieceKind.Doorway, PieceMaterial.Timber, 0, 0, 0, Turn: 0));
            things.SyncBuiltStructures(pieces, new BlockEntityIndex());
            string blockedBag = things.DropToGround(new Vector3(0f, 0f, 0.35f), 0f, -Vector3.UnitZ, ItemCatalog.Torch, 1);
            SavedContainerThing blockedSaved = things.BuildSnapshot().Containers.Single(c => c.Id == blockedBag);
            Check.That(blockedSaved.WorldZ > 0.1d, $"drop facing shut door stayed on player side (WorldZ={blockedSaved.WorldZ:F2})");

            // Drop in open ground at (10, 0, 0) twice within 0.6 m -> merges into ONE bag.
            bagId = things.DropToGround(new Vector3(10f, 0f, 0f), 0f, -Vector3.UnitZ, ItemCatalog.Bandage, 2);
            string mergedId = things.DropToGround(new Vector3(10.1f, 0f, 0f), 0f, -Vector3.UnitZ, ItemCatalog.Torch, 3);
            Check.Equal(bagId, mergedId, "second drop within 0.6 m merges into existing ground bag");
            Check.Equal(2, things.GroundBagCount, "merged drop keeps ground bag count at 2 (door-side + open)");

            // Origin rebase preserves exact 64-bit world coords and moves Things local spot cleanly.
            SavedContainerThing beforeRebase = things.BuildSnapshot().Containers.Single(c => c.Id == bagId);
            frame.Commit(512, 0, -256);
            things.OnOriginRebased();
            SavedContainerThing afterRebase = things.BuildSnapshot().Containers.Single(c => c.Id == bagId);
            Check.Equal(beforeRebase.WorldX, afterRebase.WorldX, "origin rebase preserves bag 64-bit WorldX");
            Check.Equal(beforeRebase.WorldZ, afterRebase.WorldZ, "origin rebase preserves bag 64-bit WorldZ");
            Check.That(things.Things.TryGet(bagId, out Usable rebasedUsable), "rebased bag still registered in Things");
            Vector3 expectedLocal = frame.ToLocal(afterRebase.WorldX, afterRebase.WorldY, afterRebase.WorldZ);
            Check.That(Vector3.Distance(rebasedUsable.Placed.At, expectedLocal) < 0.01f, "rebased bag local position matches new WorldFrame");

            // Multi-use hold-for-list on stocked bag (Pick up + Look inside): holding past HoldFor reveals 2 choices.
            Vector3 bagEye = expectedLocal + new Vector3(0f, 1.62f, 1.5f);
            Vector3 bagForward = Vector3.Normalize(expectedLocal + new Vector3(0f, 0.15f, 0f) - bagEye);
            things.StepUseKey(true, 0.05f, bagEye, bagForward);
            things.StepUseKey(true, 0.40f, bagEye, bagForward);
            Check.That(things.CurrentPrompt is { ShowingList: true, Choices.Count: 2 },
                $"holding E on stocked ground bag opens 2-choice list (showing={things.CurrentPrompt?.ShowingList}, choices={things.CurrentPrompt?.Choices.Count})");
            things.MoveHoldList(1); // Choose "Look inside"
            (_, string? inspectOutcome) = things.StepUseKey(false, 0.05f, bagEye, bagForward);
            Check.That(inspectOutcome is not null && inspectOutcome.Contains("holds:", StringComparison.OrdinalIgnoreCase),
                $"releasing on second choice inspects bag without taking ({inspectOutcome ?? "null"})");
            Check.Equal(2, things.GroundBagCount, "inspecting bag leaves bag and items untouched");
        }

        // Reload in fresh session and pick up the bag completely -> bag auto-removes when empty.
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession session2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            holdings2.StartOver();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => session2, () => session2, host2.Engine.Audio);
            using WorldThingsModule things2 = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, (_, _) => 0d, () => false);
            things2.Start();

            Check.Equal(2, things2.GroundBagCount, "both ground bags survive save/reload");
            int bandagesBefore = holdings2.Held().Where(s => s.Item == ItemCatalog.Bandage).Sum(s => s.Count);
            int torchesBefore = holdings2.Held().Where(s => s.Item == ItemCatalog.Torch).Sum(s => s.Count);
            things2.UseThing(bagId, WorldThingsModule.TakeVerb.Name);
            int bandagesAfter = holdings2.Held().Where(s => s.Item == ItemCatalog.Bandage).Sum(s => s.Count);
            int torchesAfter = holdings2.Held().Where(s => s.Item == ItemCatalog.Torch).Sum(s => s.Count);
            Check.Equal(bandagesBefore + 2, bandagesAfter, "picking up ground bag transfers Bandages");
            Check.Equal(torchesBefore + 3, torchesAfter, "picking up ground bag transfers Torches");
            Check.Equal(1, things2.GroundBagCount, "emptied ground bag removes itself automatically");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 5. Dynamic interactables (keeper/sled/boat unaimed fallback), stale-target refusal, and ThingsOverlay.
Check.Section("Dynamic interactables, unaimed fallback edge-trigger, stale-target refusal, and ThingsOverlay (#13108)", () =>
{
    string dir = TempFolder("dynamic");
    try
    {
        (EngineTestHost host, _, ProductStore store, _, _, _, WorldThingsModule things, _, _) = CreateRig(dir, identity);
        using (host)
        using (store)
        using (things)
        {
            int keeperCalls = 0;
            int boatCalls = 0;
            things.SyncDynamicThings(
            [
                new DynamicWorldThing(
                    Id: "keeper:inn:1",
                    Action: "talk",
                    Label: "Talk to Margot",
                    Detail: "The Tidewater",
                    LocalPosition: new Vector3(0f, 1.5f, -2f),
                    ReachMetres: 3.8f,
                    HalfExtents: new Vector3(0.55f, 0.95f, 0.55f),
                    Run: () => { keeperCalls++; return "Talking to Margot"; }),
                new DynamicWorldThing(
                    Id: "boat:party",
                    Action: "boat",
                    Label: "Step ashore from the Canoe",
                    Detail: string.Empty,
                    LocalPosition: new Vector3(0f, 0f, 5f),
                    ReachMetres: 4.0f,
                    HalfExtents: new Vector3(1.2f, 0.8f, 1.8f),
                    Run: () => { boatCalls++; return "Stepped ashore"; },
                    UnaimedFallback: true),
            ]);

            // Aiming at keeper shows exact keeper prompt and E invokes keeper.
            Vector3 eye = new(0f, 1.62f, 0f);
            things.RefreshGaze(eye, -Vector3.UnitZ);
            Check.Equal("Talk to Margot", things.CurrentPrompt?.Label, "aiming at keeper shows unified keeper prompt");
            Check.Equal("The Tidewater", things.CurrentPrompt?.Detail, "keeper prompt includes place detail");
            things.StepUseKey(true, 0.05f, eye, -Vector3.UnitZ);
            things.StepUseKey(false, 0.05f, eye, -Vector3.UnitZ);
            Check.Equal(1, keeperCalls, "pressing E while aiming at keeper runs keeper handler");

            // Looking away into empty sky falls back to seated boat dismount ONCE on press (not while held).
            things.RefreshGaze(eye, Vector3.UnitX);
            Check.Equal("Step ashore from the Canoe", things.CurrentPrompt?.Label, "unaimed gaze surfaces unaimed fallback prompt");
            things.StepUseKey(true, 0.05f, eye, Vector3.UnitX);
            things.StepUseKey(true, 0.05f, eye, Vector3.UnitX); // held frame must NOT double-fire
            things.StepUseKey(false, 0.05f, eye, Vector3.UnitX);
            Check.Equal(1, boatCalls, "unaimed fallback fires once on press and does not repeat while held");

            // Stale-target refusal: remove keeper before invoking by id.
            things.SyncDynamicThings([]);
            string stale = things.UseThing("keeper:inn:1", WorldThingsModule.UseVerb.Name);
            Check.That(stale.StartsWith("refused:", StringComparison.Ordinal), $"removed thing refuses cleanly ({stale})");

            // ThingsOverlay draws cleanly through RustyWorlds.Developing.Overlays.
            Overlays overlays = new(host.Engine.Graphics);
            overlays.Are([things.CreateOverlay()]);
            overlays.Switch("things", true);
            overlays.Draw("test", Vector3.Zero, 1, fromWithin: true);
            Check.That(overlays.On.Contains("things"), "ThingsOverlay registers and toggles under Overlays");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 6. Separate-space isolation: overworld doors/bags stay invisible inside a dungeon/debug room,
// ephemeral separate-space bags render & pick up cleanly, never leak into overworld saves, and clear on exit.
Check.Section("Separate-space isolation hides overworld things and scopes ephemeral bags (#13108)", () =>
{
    string dir = TempFolder("separate");
    try
    {
        bool separate = false;
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir });
        using ProductStore store = new(host.Engine);
        SpatialSession overworld = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        SpatialSession dungeon = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        WorldFrame frame = new();
        Holdings holdings = new(host.Engine, store, identity);
        holdings.Start();
        holdings.StartOver();
        WorldBarriers barriers = new(host.Engine.Spatial, () => separate ? dungeon : overworld, () => overworld, host.Engine.Audio);
        using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => separate);
        things.Start();

        BuildPieceSet pieces = new();
        pieces.Add(new PlacedPiece(PieceKind.Doorway, PieceMaterial.Timber, 0, 0, -2, Turn: 0));
        things.SyncBuiltStructures(pieces, new BlockEntityIndex());

        Vector3 eye = new(0f, 1.62f, 0f);
        things.RefreshGaze(eye, -Vector3.UnitZ);
        Check.Equal("Open door", things.CurrentPrompt?.Label, "overworld door is offered while in overworld");
        Check.Equal(1, things.AppearanceFacts().Length, "overworld door leaf renders in overworld");

        // Switch into separate space (dungeon/debug room).
        separate = true;
        things.RefreshGaze(eye, -Vector3.UnitZ);
        Check.That(things.CurrentPrompt is null, $"overworld door is NOT offered inside separate space (got '{things.CurrentPrompt?.Label}')");
        Check.Equal(0, things.AppearanceFacts().Length, "overworld door leaf does NOT render inside separate space");

        // Dynamic interactable in separate space (like a Combat Lab console button) IS aimed and executed via E!
        int buttonCalls = 0;
        things.SyncDynamicThings(
        [
            new DynamicWorldThing(
                Id: "roombtn:toggle-aggro",
                Action: "button",
                Label: "Toggle Passive/Hostile AI",
                Detail: "AI PASSIVE / HOSTILE",
                LocalPosition: new Vector3(0f, 1.18f, -2f),
                ReachMetres: 4.5f,
                HalfExtents: new Vector3(0.45f, 0.38f, 0.45f),
                Run: () => { buttonCalls++; return "AI hostile"; }),
        ]);
        Vector3 btnForward = Vector3.Normalize(new Vector3(0f, 0.90f, -2f) - eye);
        things.RefreshGaze(eye, btnForward);
        Check.Equal("Toggle Passive/Hostile AI", things.CurrentPrompt?.Label, "separate-space console button is offered via E");
        things.StepUseKey(true, 0.05f, eye, btnForward);
        things.StepUseKey(false, 0.05f, eye, btnForward);
        Check.Equal(1, buttonCalls, "pressing E inside separate space activates separate-space console button");
        things.SyncDynamicThings([]);

        // Dropping an item inside a separate space creates an ephemeral bag that renders inside,
        // is pickable inside, never appears in persisted overworld snapshot, and clears on exit.
        string sepBag = things.DropToGround(new Vector3(0f, 0f, 0f), 0f, -Vector3.UnitZ, ItemCatalog.Torch, 2);
        Check.Equal(1, things.AppearanceFacts().Length, "ephemeral separate-space bag renders inside separate space");
        Check.Equal(0, things.BuildSnapshot().Containers.Count, "ephemeral separate-space bag never leaks into overworld WorldThings save");

        things.ClearSeparateSpaceThings();
        Check.Equal(0, things.AppearanceFacts().Length, "ClearSeparateSpaceThings removes ephemeral bags on space close");
        Check.That(!things.Things.TryGet(sepBag, out Usable _), "cleared ephemeral bag is removed from Things");

        // Returning to overworld restores the overworld door cleanly.
        separate = false;
        things.RefreshGaze(eye, -Vector3.UnitZ);
        Check.Equal("Open door", things.CurrentPrompt?.Label, "overworld door is offered again on return to overworld");
    }
    finally { Directory.Delete(dir, true); }
});

Console.WriteLine("Things checks: all 6 sections passed (doors + barriers + crowd, one-way tower gate, partial caches, ground bags + rebase + hold list, dynamic interactables + overlay, separate-space isolation).");
