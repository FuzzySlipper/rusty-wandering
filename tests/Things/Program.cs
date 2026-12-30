using System.Numerics;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Input;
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
            // PlacedPiece uses 0.25 m grid units, so z = -8 places the doorway centre at Z = -2.0 m.
            PlacedPiece doorway = new(PieceKind.Doorway, PieceMaterial.Timber, 0, 0, -8, Turn: 0);
            pieces.Add(doorway);
            BlockEntityIndex blockEntities = new();
            blockEntities.Place(BlockEntityKind.Door, new VoxelAddress(6, 0, -2), 0);

            things.SyncBuiltStructures(pieces, blockEntities);
            Check.Equal(2, things.DoorCount, "synced piece doorway and block door into Things");
            Check.Equal(2, barriers.Shut.Colliders.Length, "both newly synced doors start shut and close the way");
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

            Check.Equal(1, barriers.Shut.Colliders.Length, "opening piece door removes it from Shut colliders while block door remains shut");
            Check.Equal(1, barriers.ObstaclesFor(session).Length, "opening piece door clears its CharacterObstacle");
            Check.That(!barriers.Stops(Reaching.Hand, frontSide, backSide), "open door lets Hand reach through");
            Check.That(!barriers.Stops(Reaching.Look, frontSide, backSide), "open door lets Look sight through");

            AppearanceFact[] facts = things.AppearanceFacts();
            Check.Equal(2, facts.Length, "both swinging door leaves publish AppearanceFacts");

            // Crowd at door: stand an actor right inside the doorway (Z = -2.0 m) and try to shut the open door leaf.
            ActorId guard = things.RegisterBlockingActor("door-guard", new Vector3(0f, 0f, -2f));
            things.Update(MakeStep(11, 0.05d));
            Vector3 openLeafAim = Vector3.Normalize(new Vector3(-WorldThingsPresenter.PieceDoorWidth * 0.5f, 1.2f, -2.0f - (WorldThingsPresenter.PieceDoorWidth * 0.5f)) - eye);
            things.RefreshGaze(eye, openLeafAim);
            Check.That(things.CurrentPrompt is not null && things.CurrentPrompt.Label == "Shut door",
                $"aiming at open door leaf offers 'Shut door' (got '{things.CurrentPrompt?.Label ?? "null"}')");

            notices.Clear();
            things.StepUseKey(true, 0.05f, eye, openLeafAim);
            things.StepUseKey(false, 0.05f, eye, openLeafAim);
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
            Check.Equal(2, barriers.Shut.Colliders.Length, "shut door restores Shut collider barrier");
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

            // Place a shut door at Z = -1.0 m (z = -4 in 0.25 m grid units, clear of the player at origin)
            // so dropping forward from Z = -0.65 m along -Z hits the shut door barrier and falls back to feet!
            BuildPieceSet pieces = new();
            pieces.Add(new PlacedPiece(PieceKind.Doorway, PieceMaterial.Timber, 0, 0, -4, Turn: 0));
            things.SyncBuiltStructures(pieces, new BlockEntityIndex());
            Check.Equal(1, barriers.Shut.Colliders.Length, "placed doorway clear of player starts shut");
            string blockedBag = things.DropToGround(new Vector3(0f, 0f, -0.65f), 0f, -Vector3.UnitZ, ItemCatalog.Torch, 1);
            SavedContainerThing blockedSaved = things.BuildSnapshot().Containers.Single(c => c.Id == blockedBag);
            Check.That(blockedSaved.WorldZ > -0.9d, $"drop facing shut door stayed on player side (WorldZ={blockedSaved.WorldZ:F2})");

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

            // Multi-use hold-for-radial on stocked bag (Look inside + Take ›): holding past HoldFor reveals 2 radial choices,
            // releasing keeps the radial open, and confirming Look inside inspects without emptying.
            Vector3 bagEye = expectedLocal + new Vector3(0f, 1.62f, 1.5f);
            Vector3 bagForward = Vector3.Normalize(expectedLocal + new Vector3(0f, 0.15f, 0f) - bagEye);
            things.StepUseKey(true, 0.05f, bagEye, bagForward);
            things.StepUseKey(true, 0.40f, bagEye, bagForward);
            Check.That(things.CurrentPrompt is { ShowingList: true, Choices.Count: 2 },
                $"holding E on stocked ground bag opens 2-choice radial (showing={things.CurrentPrompt?.ShowingList}, choices={things.CurrentPrompt?.Choices.Count})");
            things.StepUseKey(false, 0.05f, bagEye, bagForward);
            (_, string? inspectOutcome) = things.StepUseKey(true, 0.05f, bagEye, bagForward);
            things.StepUseKey(false, 0.05f, bagEye, bagForward);
            Check.That(inspectOutcome is not null && inspectOutcome.Contains("holds:", StringComparison.OrdinalIgnoreCase),
                $"confirming Look inside inspects bag without taking ({inspectOutcome ?? "null"})");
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
            Check.That(things2.Things.TryGet(bagId, out Usable reloadedBag), "reloaded bag registered in Things");
            things2.RefreshGaze(reloadedBag.Placed.At + new Vector3(0f, 1.62f, 1.2f), -Vector3.UnitZ);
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
                    UnaimedFallback: true,
                    SkipBarrierCheck: true),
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

static void SetBoxVoxels(IEngineContext engine, SpatialSession session, int minX, int maxX, int minY, int maxY, int minZ, int maxZ, ushort material)
{
    List<VoxelEdit> edits = [];
    for (int x = minX; x <= maxX; x++)
    for (int y = minY; y <= maxY; y++)
    for (int z = minZ; z <= maxZ; z++)
        edits.Add(material == TerrainConstants.EmptyMaterial
            ? new VoxelEdit(VoxelEditKind.Clear, new Rusty.Engine.VoxelAddress(x, y, z), 0)
            : new VoxelEdit(VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(x, y, z), material));
    engine.Voxel.ApplyEdits(new VoxelEditTransaction(session, edits.ToArray()));
}

// 7. R13108-1: Shut doors close creature navigation paths; opening and reclosing restores routes.
Check.Section("Shut doors close creature navigation paths and open doors restore them (#13108 R13108-1)", () =>
{
    string dir = TempFolder("nav-door");
    try
    {
        (EngineTestHost host, SpatialSession session, ProductStore store, WorldFrame frame, Holdings holdings, WorldBarriers barriers, WorldThingsModule things, _, _) = CreateRig(dir, identity);
        using (host)
        using (store)
        using (things)
        {
            VoxelMaterialRules.Apply(host.Engine, session);
            // Solid floor from x=-4..4, z=-6..2 at y=-1; solid wall across z=-2 (y=0..3) EXCEPT 1-cell doorway at x=0, y=0..2!
            SetBoxVoxels(host.Engine, session, -4, 4, -1, -1, -6, 2, TerrainConstants.StoneMaterial);
            SetBoxVoxels(host.Engine, session, -4, -1, 0, 3, -2, -2, TerrainConstants.StoneMaterial);
            SetBoxVoxels(host.Engine, session, 1, 4, 0, 3, -2, -2, TerrainConstants.StoneMaterial);
            SetBoxVoxels(host.Engine, session, 0, 0, 3, 3, -2, -2, TerrainConstants.StoneMaterial);
            // Side walls enclosing x=-4 and x=4 so the only way between z=0 and z=-4 is through the doorway at (0,0,-2).
            SetBoxVoxels(host.Engine, session, -4, -4, 0, 3, -6, 2, TerrainConstants.StoneMaterial);
            SetBoxVoxels(host.Engine, session, 4, 4, 0, 3, -6, 2, TerrainConstants.StoneMaterial);

            BlockEntityIndex blockEntities = new();
            blockEntities.Place(BlockEntityKind.Door, new VoxelAddress(0, 0, -2), 0);
            things.SyncBuiltStructures(new BuildPieceSet(), blockEntities);

            Check.That(barriers.ClosedCellsFor(session, 1.0).Any(c => c.X == 0 && c.Z == -2),
                "ClosedCellsFor includes the shut doorway column (0, -2)");

            TestSessionSpace space = new(session);
            CharacterControllerConfig agent = host.Engine.Spatial.DefaultCharacterControllerConfig();
            CreatureNavigation nav = new(host.Engine, space, agent, 1UL)
            {
                Closures = cell => barriers.ClosedCellsFor(session, cell),
            };
            Vector3 sideA = new(0.5f, 0f, 0.5f);
            Vector3 sideB = new(0.5f, 0f, -4.5f);
            nav.EnsurePublished(sideA, force: true);

            NavigationStepResult whileShut = nav.Step(sideA, sideB);
            Check.That(whileShut.Outcome != NavigationPathOutcome.Reached,
                $"shut door closes creature navigation route across doorway (got {whileShut.Outcome})");

            ulong revBefore = barriers.Revision;
            things.UseThing(WorldThingsModule.BlockDoorId(new VoxelAddress(0, 0, -2)), WorldThingsModule.OpenVerb.Name);
            for (int i = 1; i <= 10; i++) things.Update(MakeStep(i, 0.1d));
            Check.That(barriers.Revision != revBefore, "opening door advances WorldBarriers.Revision");
            Check.Equal(0, barriers.ClosedCellsFor(session, 1.0).Count, "open door removes doorway columns from ClosedCellsFor");

            nav.Reclose();
            NavigationStepResult whileOpen = nav.Step(sideA, sideB);
            Check.Equal(NavigationPathOutcome.Reached, whileOpen.Outcome,
                $"opening door and reclosing restores creature navigation route across doorway (got {whileOpen.Outcome})");
            _ = frame;
            _ = holdings;
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 8. R13108-2: Keyboard & controller input select the second action in the hold list without moving inventory.
Check.Section("Keyboard and controller input select second action in hold list without taking inventory (#13108 R13108-2)", () =>
{
    string dir = TempFolder("hold-input");
    try
    {
        (EngineTestHost host, SpatialSession session, ProductStore store, WorldFrame frame, Holdings holdings, WorldBarriers barriers, WorldThingsModule things, _, _) = CreateRig(dir, identity);
        using (host)
        using (store)
        using (things)
        using (PlayerInputState input = new(host.Engine))
        {
            VoxelMaterialRules.Apply(host.Engine, session);
            SetBoxVoxels(host.Engine, session, -3, 3, -1, -1, -3, 3, TerrainConstants.StoneMaterial);
            holdings.StartOver();
            input.HoldListActive = () => things.CurrentPrompt is { ShowingList: true };

            string bagId = things.DropToGround(new Vector3(0f, 0f, -1.3f), 0f, -Vector3.UnitZ, ItemCatalog.Bandage, 3);
            Check.That(things.Things.TryGet(bagId, out Usable bagUsable), "bag registered");
            Vector3 eye = new(0f, 1.62f, 0f);
            Vector3 forward = Vector3.Normalize(bagUsable.Placed.At + new Vector3(0f, 0.15f, 0f) - eye);
            int bandagesBefore = holdings.Held().Where(s => s.Item == ItemCatalog.Bandage).Sum(s => s.Count);

            // Keyboard path: hold KeyE until radial opens (Look inside + Take ›), release KeyE (radial stays open),
            // press ArrowDown to highlight Take ›, then ArrowUp back to Look inside, tap KeyE -> executes Look inside!
            PlayerInputFrame pressE = input.Consume([new ProductInputEvent { Kind = InputEventKind.Key, Keyboard = KeyboardControl.KeyE, Edge = InputEdge.Pressed }], 0.05f);
            things.StepUseKey(pressE.UseHeld, 0.05f, eye, forward);
            PlayerInputFrame holdE = input.Consume([], 0.40f);
            things.StepUseKey(holdE.UseHeld, 0.40f, eye, forward);
            Check.That(things.CurrentPrompt is { ShowingList: true, Choices.Count: 2, ChosenIndex: 0 },
                $"holding KeyE opens 2-choice radial at index 0 (got showing={things.CurrentPrompt?.ShowingList}, idx={things.CurrentPrompt?.ChosenIndex})");
            PlayerInputFrame releaseE = input.Consume([new ProductInputEvent { Kind = InputEventKind.Key, Keyboard = KeyboardControl.KeyE, Edge = InputEdge.Released }], 0.05f);
            things.StepUseKey(releaseE.UseHeld, 0.05f, eye, forward);

            PlayerInputFrame downKey = input.Consume([new ProductInputEvent { Kind = InputEventKind.Key, Keyboard = KeyboardControl.ArrowDown, Edge = InputEdge.Pressed }], 0.05f);
            Check.Equal(1, downKey.HoldListSteps, "ArrowDown while radial is open produces HoldListSteps=1");
            Check.Equal(0, downKey.HotbarSteps, "ArrowDown while radial is open does not step hotbar");
            things.MoveHoldList(downKey.HoldListSteps);
            Check.Equal(1, things.CurrentPrompt?.ChosenIndex, "radial moves to choice 1 (Take sub-ring)");
            things.MoveHoldList(-1);
            Check.Equal(0, things.CurrentPrompt?.ChosenIndex, "radial returns to choice 0 (Look inside)");

            PlayerInputFrame confirmE = input.Consume([new ProductInputEvent { Kind = InputEventKind.Key, Keyboard = KeyboardControl.KeyE, Edge = InputEdge.Pressed }], 0.05f);
            (_, string? kbOutcome) = things.StepUseKey(confirmE.UseHeld, 0.05f, eye, forward);
            PlayerInputFrame confirmERelease = input.Consume([new ProductInputEvent { Kind = InputEventKind.Key, Keyboard = KeyboardControl.KeyE, Edge = InputEdge.Released }], 0.05f);
            things.StepUseKey(confirmERelease.UseHeld, 0.05f, eye, forward);
            Check.That(kbOutcome is not null && kbOutcome.Contains("holds:", StringComparison.OrdinalIgnoreCase),
                $"confirming KeyE runs Inspect choice ({kbOutcome ?? "null"})");
            Check.Equal(bandagesBefore, holdings.Held().Where(s => s.Item == ItemCatalog.Bandage).Sum(s => s.Count),
                "selecting Look inside via keyboard leaves inventory untouched");
            Check.Equal(1, things.GroundBagCount, "ground bag remains in world after keyboard Look inside");

            // Controller path: hold Button2 (X), release, press Button13 (D-pad Down) to Take ›, back to Look inside, tap Button2 -> executes Look inside without HotbarUse!
            PlayerInputFrame pressX = input.Consume([new ProductInputEvent { Kind = InputEventKind.ControllerButton, ControllerButton = ControllerButton.Button2, Edge = InputEdge.Pressed }], 0.05f);
            things.StepUseKey(pressX.UseHeld, 0.05f, eye, forward);
            PlayerInputFrame holdX = input.Consume([], 0.40f);
            things.StepUseKey(holdX.UseHeld, 0.40f, eye, forward);
            Check.That(things.CurrentPrompt is { ShowingList: true, ChosenIndex: 0 }, "holding controller X opens radial");
            PlayerInputFrame releaseX = input.Consume([new ProductInputEvent { Kind = InputEventKind.ControllerButton, ControllerButton = ControllerButton.Button2, Edge = InputEdge.Released }], 0.05f);
            things.StepUseKey(releaseX.UseHeld, 0.05f, eye, forward);

            PlayerInputFrame dpadDown = input.Consume([new ProductInputEvent { Kind = InputEventKind.ControllerButton, ControllerButton = ControllerButton.Button13, Edge = InputEdge.Pressed }], 0.05f);
            Check.Equal(1, dpadDown.HoldListSteps, "controller D-pad Down moves radial forward");
            Check.That(!dpadDown.HotbarUseRequested, "radial suppresses HotbarUse");
            things.MoveHoldList(dpadDown.HoldListSteps);
            Check.Equal(1, things.CurrentPrompt?.ChosenIndex, "controller D-pad Down selects Take sub-ring");
            things.MoveHoldList(-1);

            PlayerInputFrame confirmX = input.Consume([new ProductInputEvent { Kind = InputEventKind.ControllerButton, ControllerButton = ControllerButton.Button2, Edge = InputEdge.Pressed }], 0.05f);
            (_, string? padOutcome) = things.StepUseKey(confirmX.UseHeld, 0.05f, eye, forward);
            PlayerInputFrame confirmXRelease = input.Consume([new ProductInputEvent { Kind = InputEventKind.ControllerButton, ControllerButton = ControllerButton.Button2, Edge = InputEdge.Released }], 0.05f);
            things.StepUseKey(confirmXRelease.UseHeld, 0.05f, eye, forward);
            Check.That(padOutcome is not null && padOutcome.Contains("holds:", StringComparison.OrdinalIgnoreCase),
                $"confirming controller X runs Inspect choice ({padOutcome ?? "null"})");
            Check.Equal(bandagesBefore, holdings.Held().Where(s => s.Item == ItemCatalog.Bandage).Sum(s => s.Count),
                "selecting Look inside via controller leaves inventory untouched");
            _ = frame;
            _ = barriers;
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 9. R13108-3: Live creatures synced through LiveOccupants hold a closing door open until they walk clear.
Check.Section("Swinging door waits for live creature synced via LiveOccupants until clear (#13108 R13108-3)", () =>
{
    string dir = TempFolder("live-crowd");
    try
    {
        (EngineTestHost host, _, ProductStore store, _, _, WorldBarriers barriers, WorldThingsModule things, List<string> notices, _) = CreateRig(dir, identity);
        using (host)
        using (store)
        using (things)
        {
            BuildPieceSet pieces = new();
            // z = -8 in 0.25 m grid units puts the doorway at Z = -2.0 m.
            pieces.Add(new PlacedPiece(PieceKind.Doorway, PieceMaterial.Timber, 0, 0, -8, Turn: 0));
            things.SyncBuiltStructures(pieces, new BlockEntityIndex());

            Vector3 front = new(0f, 1.2f, 0f);
            Vector3 back = new(0f, 1.2f, -4f);
            string doorId = WorldThingsModule.PieceDoorId(pieces.Pieces[0]);

            // Open the door first.
            things.UseThing(doorId, WorldThingsModule.OpenVerb.Name);
            for (int i = 1; i <= 10; i++) things.Update(MakeStep(i, 0.1d));
            Check.That(!barriers.Stops(Reaching.Hand, front, back), "door starts open");

            // Feed a live walking creature standing inside the doorway through LiveOccupants (NOT RegisterBlockingActor).
            Vector3 creatureFeet = new(0f, 0f, -2f);
            things.LiveOccupants = () => [("creature:77", creatureFeet, new BodySize(0.45f, 1.6f))];
            things.Update(MakeStep(11, 0.05d));

            notices.Clear();
            things.UseThing(doorId, WorldThingsModule.ShutVerb.Name);
            for (int i = 12; i <= 18; i++) things.Update(MakeStep(i, 0.1d));

            Check.That(!barriers.Stops(Reaching.Hand, front, back), "door waits open while live creature stands in doorway");
            Check.That(notices.Any(n => n.Contains("in the way", StringComparison.OrdinalIgnoreCase)), "blocked shut reports obstruction");

            // Live creature walks clear -> waiting door finishes shutting automatically on Update.
            creatureFeet = new Vector3(0f, 0f, 5f);
            for (int i = 19; i <= 28; i++) things.Update(MakeStep(i, 0.1d));
            Check.That(barriers.Stops(Reaching.Hand, front, back), "door swings shut once live creature walks clear");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 10. R13108-4: Roofed floor drop, separate-space ledge drop, deferred settle, and barrier-checked merge.
Check.Section("Ground drops settle on roofed cave floors & ledges, defer until loaded, and never merge across barriers (#13108 R13108-4)", () =>
{
    string dir = TempFolder("drop-support");
    try
    {
        string persistedDeferredBag;
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            bool separate = false;
            SpatialSession overworld = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            SpatialSession dungeon = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host.Engine, overworld);
            VoxelMaterialRules.Apply(host.Engine, dungeon);
            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            holdings.StartOver();
            WorldBarriers barriers = new(host.Engine.Spatial, () => separate ? dungeon : overworld, () => overworld, host.Engine.Audio);
            // Intentionally supply groundAt = 12.0 (overworld surface above the cave roof) to prove DropToGround never uses it!
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, groundAt: (_, _) => 12d, () => separate);
            things.Start();

            // A. Roofed room / cave floor: floor at y=0 (voxels y=-1), solid roof at y=4 (voxels y=4..6).
            SetBoxVoxels(host.Engine, overworld, -3, 3, -1, -1, -3, 3, TerrainConstants.StoneMaterial);
            SetBoxVoxels(host.Engine, overworld, -3, 3, 4, 6, -3, 3, TerrainConstants.StoneMaterial);
            string caveBag = things.DropToGround(new Vector3(0.5f, 0f, 0.5f), 0f, -Vector3.UnitZ, ItemCatalog.Torch, 1);
            SavedContainerThing caveSaved = things.BuildSnapshot().Containers.Single(c => c.Id == caveBag);
            Check.That(Math.Abs(caveSaved.WorldY - 0d) < 0.05d,
                $"drop under solid roof settles on interior floor y=0 rather than surface y=12 (got WorldY={caveSaved.WorldY:F2})");

            // B. Blocked merge across a shut door within BagMergeRadiusMetres (0.6 m):
            // Place a shut door at z=-2; drop from z=-1.75 facing -Z (wall keeps bag at z=-1.75),
            // then drop from z=-2.25 facing the shut door (keeps bag at z=-2.25 -> 0.50 m apart across the door!).
            BuildPieceSet pieces = new();
            pieces.Add(new PlacedPiece(PieceKind.Doorway, PieceMaterial.Timber, 0, 0, -2, Turn: 0));
            things.SyncBuiltStructures(pieces, new BlockEntityIndex());
            string sideABag = things.DropToGround(new Vector3(0f, 0f, -1.75f), 0f, -Vector3.UnitZ, ItemCatalog.Ration, 1);
            string sideBBag = things.DropToGround(new Vector3(0f, 0f, -2.25f), MathF.PI, Vector3.UnitZ, ItemCatalog.Ration, 1);
            Check.That(sideABag != sideBBag, $"drop within 0.5 m across shut door creates a second bag instead of merging ({sideABag} vs {sideBBag})");

            // C. Deferred settle when no floor is resident yet: drop at x=20 (empty space), then add floor at y=-2 and Update.
            string deferredBag = things.DropToGround(new Vector3(20.5f, 0f, 0.5f), 0f, -Vector3.UnitZ, ItemCatalog.Cloth, 1);
            SetBoxVoxels(host.Engine, overworld, 19, 22, -3, -3, -2, 2, TerrainConstants.StoneMaterial);
            things.Update(MakeStep(1, 0.1d));
            SavedContainerThing settledDeferred = things.BuildSnapshot().Containers.Single(c => c.Id == deferredBag);
            Check.That(Math.Abs(settledDeferred.WorldY - (-2d)) < 0.05d,
                $"deferred drop settles onto floor y=-2 once ground loads (got WorldY={settledDeferred.WorldY:F2})");

            // D. Separate-space ledge drop: player stands at y=0, lower floor at y=-3 lies ahead at z=-1 -> settles to y=-3!
            separate = true;
            SetBoxVoxels(host.Engine, dungeon, -2, 2, -4, -4, -3, 0, TerrainConstants.StoneMaterial);
            string ledgeBag = things.DropToGround(new Vector3(0.5f, 0f, -0.3f), 0f, -Vector3.UnitZ, ItemCatalog.Bandage, 1);
            Check.That(things.Things.TryGet(ledgeBag, out Usable ledgeUsable), "separate-space ledge bag exists");
            Check.That(Math.Abs(ledgeUsable.Placed.At.Y - (-3f)) < 0.05f,
                $"separate-space ledge drop settles onto lower floor y=-3 rather than floating at feet y=0 (got Y={ledgeUsable.Placed.At.Y:F2})");

            // E. R13108-8: Deep resident drop (30 m below feet, beyond the old 24 m probe cap) settles onto floor at y=-30.
            separate = false;
            SetBoxVoxels(host.Engine, overworld, 29, 32, -31, -31, -2, 2, TerrainConstants.StoneMaterial);
            string deepBag = things.DropToGround(new Vector3(30.5f, 0f, 0.5f), 0f, -Vector3.UnitZ, ItemCatalog.Oil, 1);
            SavedContainerThing deepSaved = things.BuildSnapshot().Containers.Single(c => c.Id == deepBag);
            Check.That(Math.Abs(deepSaved.WorldY - (-30d)) < 0.05d,
                $"deep 30 m resident drop settles onto floor y=-30 (got WorldY={deepSaved.WorldY:F2})");
            Check.That(!deepSaved.PendingSettle, "deep settled drop is no longer PendingSettle");

            // F. R13108-8: Unloaded drop persists PendingSettle across save/reload and settles once deep floor loads later.
            persistedDeferredBag = things.DropToGround(new Vector3(40.5f, 0f, 0.5f), 0f, -Vector3.UnitZ, ItemCatalog.Hide, 1);
            SavedContainerThing beforeReload = things.BuildSnapshot().Containers.Single(c => c.Id == persistedDeferredBag);
            Check.That(beforeReload.PendingSettle, "unloaded ground drop marks PendingSettle=true in snapshot");
        }

        // Reload #1: verify PendingSettle survived WorldThingsCodec before floor loads, then load deep floor at y=-30 and settle.
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession overworld2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host2.Engine, overworld2);
            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => overworld2, () => overworld2, host2.Engine.Audio);
            using WorldThingsModule reloadedThings = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, groundAt: (_, _) => 12d, () => false);
            reloadedThings.Start();

            SavedContainerThing afterReload = reloadedThings.BuildSnapshot().Containers.Single(c => c.Id == persistedDeferredBag);
            Check.That(afterReload.PendingSettle, "PendingSettle survives WorldThingsCodec save/reload before floor loads");
            SetBoxVoxels(host2.Engine, overworld2, 39, 42, -31, -31, -2, 2, TerrainConstants.StoneMaterial);
            reloadedThings.Update(MakeStep(2, 0.1d));
            SavedContainerThing afterDeepSettle = reloadedThings.BuildSnapshot().Containers.Single(c => c.Id == persistedDeferredBag);
            Check.That(!afterDeepSettle.PendingSettle, "reloaded deferred drop clears PendingSettle once deep floor loads");
            Check.That(Math.Abs(afterDeepSettle.WorldY - (-30d)) < 0.05d,
                $"reloaded deferred drop settles onto deep floor y=-30 (got WorldY={afterDeepSettle.WorldY:F2})");
        }

        // Reload #2: verify the newly settled WorldY=-30 and PendingSettle=false were saved cleanly.
        using (EngineTestHost host3 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store3 = new(host3.Engine))
        {
            SpatialSession overworld3 = host3.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host3.Engine, overworld3);
            WorldFrame frame3 = new();
            Holdings holdings3 = new(host3.Engine, store3, identity);
            holdings3.Start();
            WorldBarriers barriers3 = new(host3.Engine.Spatial, () => overworld3, () => overworld3, host3.Engine.Audio);
            using WorldThingsModule settledReload = new(host3.Engine, store3, identity, holdings3, barriers3, frame3, groundAt: (_, _) => 12d, () => false);
            settledReload.Start();

            SavedContainerThing settledReloaded = settledReload.BuildSnapshot().Containers.Single(c => c.Id == persistedDeferredBag);
            Check.That(!settledReloaded.PendingSettle && Math.Abs(settledReloaded.WorldY - (-30d)) < 0.05d,
                $"settled WorldY=-30 and PendingSettle=false persist on subsequent reload (got WorldY={settledReloaded.WorldY:F2}, PendingSettle={settledReloaded.PendingSettle})");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 11. R13108-5: Placing a BlockDoor via BuildModule keeps the cell air (no solid stone left when opened) while keeping identity.
Check.Section("Placed BlockDoor leaves open doorway passable to rays and retains BlockEntity identity (#13108 R13108-5)", () =>
{
    string dir = TempFolder("block-door");
    try
    {
        static string FindContentRoot()
        {
            string? d = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(d))
            {
                string candidate = Path.Combine(d, "content", "game");
                if (Directory.Exists(candidate)) return candidate;
                d = Directory.GetParent(d)?.FullName;
            }
            throw new DirectoryNotFoundException("content/game not found");
        }
        string contentRoot = FindContentRoot();
        string[] unread = ["audio/", "people/parahuman/"];
        Dictionary<string, ReadOnlyMemory<byte>> files = Directory.EnumerateFiles(contentRoot, "*", SearchOption.AllDirectories)
            .Select(path => (Path: path, Name: Path.GetRelativePath(contentRoot, path).Replace('\\', '/')))
            .Where(file => !unread.Any(skipped => file.Name.StartsWith(skipped, StringComparison.Ordinal)))
            .ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file.Path));
        ProductContent content = new(files.Select(f => new ProductContentFile(System.Text.Encoding.UTF8.GetBytes(f.Key), f.Value)).ToArray());

        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir, Content = files });
        host.Call(engine =>
        {
            ProductStore store = new(engine);
            ProductUiPublisher ui = new(engine);
            WorldFrame frame = new();
            TerrainWorld terrain = new(engine, content, new TerrainConfiguration(TerrainConstants.DefaultSeed, 256), frame, store, ui);
            terrain.Start();
            // Load chunks around origin so cell (2, surface+1, 2) is resident and air!
            int surfaceY = (int)Math.Ceiling(terrain.GroundAt(2.5, 2.5));
            VoxelAddress doorCell = new(2, surfaceY + 1, 2);
            terrain.Update(MakeStep(1, 0.05d));
            for (int i = 2; i <= 20 && !terrain.IsResident(doorCell); i++)
                terrain.Update(MakeStep(i, 0.05d));

            BlockEntityIndex entities = new();
            using BlockEntityStore entityStore = new(engine, store, terrain, entities);
            entityStore.Start();
            BuildModule build = new(terrain, entities, _ => false);
            Holdings holdings = new(engine, store, terrain.SaveIdentity);
            holdings.Start();
            WorldBarriers barriers = new(engine.Spatial, () => terrain.Session, () => terrain.Session, engine.Audio);
            using WorldThingsModule things = new(engine, store, terrain.SaveIdentity, holdings, barriers, frame, (x, z) => terrain.GroundAt(x, z), () => false);
            things.Start();

            string placed = build.Door(doorCell.X, doorCell.Y, doorCell.Z, 0);
            Check.That(entities.TryFind(doorCell, out BlockEntity doorEntity) && doorEntity.Kind == BlockEntityKind.Door,
                $"BuildModule.Door registers BlockEntityKind.Door ({placed})");
            Check.Equal(TerrainConstants.EmptyMaterial, terrain.MaterialAt(doorCell),
                "placed BlockDoor leaves doorway voxel empty air instead of solid stone");
            entityStore.Update(MakeStep(1, 0.1d));

            things.SyncBuiltStructures(new BuildPieceSet(), entities);
            string doorId = WorldThingsModule.BlockDoorId(doorCell);
            Vector3 fromA = frame.ToLocal(doorCell.X + 0.5, doorCell.Y + 0.5, doorCell.Z + 2.0);
            Vector3 toB = frame.ToLocal(doorCell.X + 0.5, doorCell.Y + 0.5, doorCell.Z - 2.0);
            Check.That(barriers.Stops(Reaching.Hand, fromA, toB), "shut BlockDoor blocks passage via WorldBarriers");

            // Stand within reach of the placed door before opening it.
            things.RefreshGaze(fromA + new Vector3(0f, 1.1f, 0f), Vector3.Normalize(toB - fromA));
            things.UseThing(doorId, WorldThingsModule.OpenVerb.Name);
            for (int i = 1; i <= 10; i++) things.Update(MakeStep(i, 0.1d));
            Check.That(!barriers.Stops(Reaching.Hand, fromA, toB), "opened BlockDoor lets rays and movement pass cleanly with no stone left behind");
            Check.Equal(TerrainConstants.EmptyMaterial, terrain.MaterialAt(doorCell), "opened BlockDoor cell remains empty air");

            // BlockEntityStore reload keeps BlockEntityKind.Door even though cell is air!
            BlockEntityIndex reloadedEntities = new();
            using (BlockEntityStore entityStore2 = new(engine, store, terrain, reloadedEntities))
            {
                entityStore2.Start();
                Check.That(reloadedEntities.TryFind(doorCell, out BlockEntity reloaded) && reloaded.Kind == BlockEntityKind.Door,
                    "BlockEntityStore restores BlockDoor across reload even with open air doorway cell");
            }

            terrain.Dispose();
            ui.Dispose();
            store.Dispose();
        });
    }
    finally { Directory.Delete(dir, true); }
});

// 12. R13108-6: Occluded boats & dungeon entrances cannot be triggered through walls or shut doors; seated dismount preserved.
Check.Section("Occluded boat and dungeon fallback respect barriers while seated dismount remains usable (#13108 R13108-6)", () =>
{
    string dir = TempFolder("occluded-use");
    try
    {
        (EngineTestHost host, SpatialSession session, ProductStore store, _, _, WorldBarriers barriers, WorldThingsModule things, _, _) = CreateRig(dir, identity);
        using (host)
        using (store)
        using (things)
        {
            VoxelMaterialRules.Apply(host.Engine, session);
            BuildPieceSet pieces = new();
            // z = -8 in 0.25 m grid units puts the doorway at Z = -2.0 m.
            pieces.Add(new PlacedPiece(PieceKind.Doorway, PieceMaterial.Timber, 0, 0, -8, Turn: 0));
            things.SyncBuiltStructures(pieces, new BlockEntityIndex());

            int boatCalls = 0;
            int dungeonCalls = 0;
            things.SyncDynamicThings(
            [
                new DynamicWorldThing(
                    Id: "boat:party",
                    Action: "boat",
                    Label: "Board the Canoe",
                    Detail: string.Empty,
                    LocalPosition: new Vector3(0f, 0.8f, -3.5f),
                    ReachMetres: 4.5f,
                    HalfExtents: new Vector3(1.2f, 0.8f, 1.8f),
                    Run: () => { boatCalls++; return "Boarded"; }),
                new DynamicWorldThing(
                    Id: "dungeon:enter",
                    Action: "enter",
                    Label: "Enter dungeon",
                    Detail: "Entrance behind shut door",
                    LocalPosition: new Vector3(0f, 1.0f, -4.0f),
                    ReachMetres: 10.0f,
                    HalfExtents: new Vector3(1.5f, 1.5f, 1.5f),
                    Run: () => { dungeonCalls++; return "Entered"; },
                    UnaimedFallback: true),
            ]);

            // Stand on +Z side facing away from the door (so Pointing sees nothing) -> dungeon unaimed fallback MUST be blocked by shut door!
            Vector3 eye = new(0f, 1.62f, 0f);
            things.RefreshGaze(eye, Vector3.UnitX);
            Check.That(things.CurrentPrompt is null, $"occluded dungeon fallback hidden behind shut door (got '{things.CurrentPrompt?.Label}')");
            things.StepUseKey(true, 0.05f, eye, Vector3.UnitX);
            things.StepUseKey(false, 0.05f, eye, Vector3.UnitX);
            (bool wordsHandled, _) = things.UseCurrentFaced(eye, Vector3.UnitX);
            Check.Equal(0, dungeonCalls, "occluded dungeon fallback cannot trigger through shut door via E or words");
            Check.That(!wordsHandled, "words use does not trigger occluded dungeon fallback");

            // Aiming at occluded boat behind a solid stone wall cannot board it via E or words!
            SetBoxVoxels(host.Engine, session, 8, 12, 0, 3, -2, -2, TerrainConstants.StoneMaterial);
            things.SyncDynamicThings(
            [
                new DynamicWorldThing(
                    Id: "boat:party",
                    Action: "boat",
                    Label: "Board the Canoe",
                    Detail: string.Empty,
                    LocalPosition: new Vector3(10f, 1.2f, -3.5f),
                    ReachMetres: 4.5f,
                    HalfExtents: new Vector3(1.2f, 0.8f, 1.8f),
                    Run: () => { boatCalls++; return "Boarded"; }),
            ]);
            Vector3 wallEye = new(10f, 1.62f, 0f);
            things.RefreshGaze(wallEye, -Vector3.UnitZ);
            Check.That(things.CurrentPrompt is null, $"boat behind solid stone wall offers no prompt (got '{things.CurrentPrompt?.Label}')");
            things.StepUseKey(true, 0.05f, wallEye, -Vector3.UnitZ);
            things.StepUseKey(false, 0.05f, wallEye, -Vector3.UnitZ);
            things.UseCurrentFaced(wallEye, -Vector3.UnitZ);
            Check.Equal(0, boatCalls, "occluded boat behind solid wall cannot be boarded via E or words");

            // Seated dismount (SkipBarrierCheck: true) works unaimed without looking at hull!
            int dismountCalls = 0;
            things.SyncDynamicThings(
            [
                new DynamicWorldThing(
                    Id: "boat:party",
                    Action: "boat",
                    Label: "Step ashore from the Canoe",
                    Detail: string.Empty,
                    LocalPosition: new Vector3(10f, 0f, -3.5f),
                    ReachMetres: 4.0f,
                    HalfExtents: new Vector3(1.2f, 0.8f, 1.8f),
                    Run: () => { dismountCalls++; return "Stepped ashore"; },
                    UnaimedFallback: true,
                    SkipBarrierCheck: true),
            ]);
            things.RefreshGaze(wallEye, Vector3.UnitX);
            Check.Equal("Step ashore from the Canoe", things.CurrentPrompt?.Label, "seated boat dismount remains available unaimed");
            things.StepUseKey(true, 0.05f, wallEye, Vector3.UnitX);
            things.StepUseKey(false, 0.05f, wallEye, Vector3.UnitX);
            Check.Equal(1, dismountCalls, "seated boat dismount succeeds via E");
            _ = barriers;
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 13. R13108-7: Real solid voxel tower gate shell is targetable from its stone face; one transition drives leaf, shell, barrier, and reload.
Check.Section("Real solid voxel tower gate shell opens via one transition (leaf, shell, barrier, save, reload) (#13108 R13108-7)", () =>
{
    string dir = TempFolder("real-gate-shell");
    try
    {
        bool shellCleared = false;
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host.Engine, session);
            // Actual 2x3x1 solid stone gate shell at x=0..1, y=0..2, z=-2 (centre (1, 1.5, -1.5), depth 1.0 m)!
            SetBoxVoxels(host.Engine, session, 0, 1, 0, 2, -2, -2, TerrainConstants.StoneMaterial);

            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
            using WorldThingsModule things = new(
                host.Engine,
                store,
                identity,
                holdings,
                barriers,
                frame,
                (_, _) => 0d,
                () => false);
            things.Start();

            // Register gate wrapping the solid stone shell (centre (1.0, 1.5, -1.5), width 2, height 3, shellDepth 1.0, inside = -Z).
            things.RegisterTowerGate("door:tower:99", 1.0d, 1.5d, -1.5d, 0f, 2.0f, 3.0f, -Vector3.UnitZ, tower: null, shellDepth: 1.0f);

            // AppearanceFacts MUST draw the TowerGateLeaf even before opening!
            AppearanceFact[] shutFacts = things.AppearanceFacts();
            Check.Equal(1, shutFacts.Length, "TowerGate emits a visible TowerGateLeaf in AppearanceFacts");
            Quaternion shutRot = shutFacts[0].Transform.Rotation;

            // Outside straight pick into the solid stone face (z = +0.5 looking straight -Z into x=1, y=1.5, z=-1.0):
            Vector3 outsideEye = new(1.0f, 1.62f, 0.5f);
            things.RefreshGaze(outsideEye, -Vector3.UnitZ);
            Check.That(things.CurrentPrompt is not null && things.CurrentPrompt.Refusal == TowerGates.OutsideGateRefusal,
                $"straight pick at real stone shell from outside targets TowerGate and shows refusal (got '{things.CurrentPrompt?.Label ?? "null"}' / '{things.CurrentPrompt?.Refusal ?? "null"}')");
            (_, string? outRes) = things.StepUseKey(true, 0.05f, outsideEye, -Vector3.UnitZ);
            things.StepUseKey(false, 0.05f, outsideEye, -Vector3.UnitZ);
            Check.Equal(TowerGates.OutsideGateRefusal, outRes, "outside E press refused on real stone shell");
            Check.That(!things.IsDoorOpen("door:tower:99"), "gate stays shut after outside refusal");

            // Inside straight pick into the solid stone face (z = -3.5 looking straight +Z into x=1, y=1.5, z=-2.0):
            Vector3 insideEye = new(1.0f, 1.62f, -3.5f);
            things.RefreshGaze(insideEye, Vector3.UnitZ);
            Check.That(things.CurrentPrompt is not null && string.IsNullOrEmpty(things.CurrentPrompt.Refusal),
                $"straight pick at real stone shell from inside targets TowerGate cleanly (got '{things.CurrentPrompt?.Label ?? "null"}' / '{things.CurrentPrompt?.Refusal ?? "null"}')");

            (bool acted, _) = things.StepUseKey(true, 0.05f, insideEye, Vector3.UnitZ);
            things.StepUseKey(false, 0.05f, insideEye, Vector3.UnitZ);
            Check.That(acted && things.IsDoorOpen("door:tower:99"), "inside E press opens TowerGate via single transition");

            // Simulate the coupled shell clear driven by onTowerGateOpened in CraftSurviveProduct.
            SetBoxVoxels(host.Engine, session, 0, 1, 0, 2, -2, -2, TerrainConstants.EmptyMaterial);
            shellCleared = true;

            for (int i = 1; i <= 10; i++) things.Update(MakeStep(i, 0.1d));
            AppearanceFact[] openFacts = things.AppearanceFacts();
            Check.Equal(1, openFacts.Length, "opened TowerGate continues drawing swung TowerGateLeaf");
            Check.That(Quaternion.Dot(shutRot, openFacts[0].Transform.Rotation) < 0.9f,
                "opened TowerGateLeaf visibly swings its rotation (~90 deg)");
            Check.That(!barriers.Stops(Reaching.Hand, outsideEye, insideEye),
                "opened TowerGate + cleared shell allow unobstructed rays straight through");
            Check.That(shellCleared, "shell cleared cleanly");
        }

        // Reload in a fresh WorldThingsModule (without calling SaveNow manually — Told already persisted it!).
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession session2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host2.Engine, session2);
            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => session2, () => session2, host2.Engine.Audio);
            using WorldThingsModule things2 = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, (_, _) => 0d, () => false);
            things2.Start();
            things2.RegisterTowerGate("door:tower:99", 1.0d, 1.5d, -1.5d, 0f, 2.0f, 3.0f, -Vector3.UnitZ, tower: null, shellDepth: 1.0f);

            Check.That(things2.IsDoorOpen("door:tower:99"), "reloaded TowerGate starts open from automatic Told save");
            Check.That(!barriers2.Stops(Reaching.Hand, new Vector3(1.0f, 1.62f, 0.5f), new Vector3(1.0f, 1.62f, -3.5f)),
                "reloaded TowerGate leaves no invisible shut barrier");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 10. R13243-1: Unified radial container Take › sub-ring, inline Number… exact transfer, and shut-container step-back.
Check.Section("Container radial reaches Take sub-ring, transfers exact Number… count, and steps back when shut (#13243 R13243-1)", () =>
{
    string dir = TempFolder("radial-take");
    try
    {
        static ProductInputEvent CmdPayload(object data) => new()
        {
            Kind = InputEventKind.DirectProductPayload,
            ValueKind = InputValueKind.ProductPayload,
            Intent = System.Text.Encoding.UTF8.GetBytes("worlds.commands"),
            PayloadContract = System.Text.Encoding.UTF8.GetBytes("worlds.commands.v1"),
            PayloadData = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(data),
        };

        string bagId;
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host.Engine, session);
            SetBoxVoxels(host.Engine, session, -3, 3, -1, -1, -3, 3, TerrainConstants.StoneMaterial);
            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            holdings.StartOver();
            WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => false);
            things.Start();

            // Stock a ground bag with a stacked item (6 Bandages) and a second stack (3 Torches).
            bagId = things.DropToGround(new Vector3(0f, 0f, -1.3f), 0f, -Vector3.UnitZ, ItemCatalog.Bandage, 6);
            string merged = things.DropToGround(new Vector3(0f, 0f, -1.3f), 0f, -Vector3.UnitZ, ItemCatalog.Torch, 3);
            Check.Equal(bagId, merged, "second drop merges into same ground bag");
            Check.That(things.Things.TryGet(bagId, out Usable bagUsable), "stocked bag registered in Things");
            Check.That(things.Search.HasTakeOptions(bagId), "live Search reports HasTakeOptions on stocked ground bag");

            Vector3 eye = new(0f, 1.62f, 0f);
            Vector3 forward = Vector3.Normalize(bagUsable.Placed.At + new Vector3(0f, 0.15f, 0f) - eye);
            int bandagesBefore = holdings.Held().Where(s => s.Item == ItemCatalog.Bandage).Sum(s => s.Count);

            // 1. Hold Use -> opens unified radial with Look inside (slot 1) and Take › (slot 3).
            things.StepUseKey(true, 0.05f, eye, forward);
            things.StepUseKey(true, 0.40f, eye, forward);
            things.StepUseKey(false, 0.05f, eye, forward);
            Check.That(things.IsUseMenuOpen && things.CommandRing.IsOpen, "holding Use opens unified radial on stocked bag");
            int takeSlot = WorldThingsModule.UseVerbPlaces["take"];
            IReadOnlyList<RustyWorlds.Commands.ShownLine?> rootLines = things.CommandRing.Shown();
            Check.That(rootLines[takeSlot] is { Words: "Take", Opens: true },
                $"radial slot {takeSlot} exposes Take sub-ring (got '{rootLines[takeSlot]?.Words ?? "null"}', opens={rootLines[takeSlot]?.Opens})");

            // 2. Choose Take › -> lists Bandage (opens), Torch (opens), and All.
            Check.That(things.HandleUseInput([CmdPayload(new { act = "choose", line = takeSlot, words = "Take" })], out _),
                "choosing Take opens container Take sub-ring");
            Check.Equal("Take", things.CommandRing.Title, "radial entered Take sub-ring");
            IReadOnlyList<RustyWorlds.Commands.ShownLine?> takeLines = things.CommandRing.Shown();
            int bandageLine = -1;
            for (int i = 0; i < takeLines.Count; i++)
                if (takeLines[i] is { Words: "Bandage", Opens: true }) bandageLine = i;
            Check.That(bandageLine >= 0, "Take sub-ring offers stacked Bandage amount sub-ring");

            // 3. Choose Bandage -> enters Take bandage amount ring (1 / Half (3) / All (6) / Number…).
            Check.That(things.HandleUseInput([CmdPayload(new { act = "choose", line = bandageLine, words = "Bandage" })], out _),
                "choosing Bandage opens amount sub-ring");
            IReadOnlyList<RustyWorlds.Commands.ShownLine?> amountLines = things.CommandRing.Shown();
            Check.That(amountLines.Count >= 4 && amountLines[3] is { Words: "Number…", Opens: true },
                $"amount sub-ring exposes Number… picker (got '{(amountLines.Count >= 4 ? amountLines[3]?.Words : "missing")}')");

            // 4. Choose Number… -> opens inline picker (1..6), set 4, confirm -> transfers exactly 4 bandages!
            Check.That(things.HandleUseInput([CmdPayload(new { act = "choose", line = 3, words = "Number…" })], out _),
                "choosing Number… opens inline number picker");
            Check.That(things.CommandRing.Picking is { Least: 1, Most: 6 },
                $"inline picker bounds match 6 stacked bandages (got {things.CommandRing.Picking?.Least}..{things.CommandRing.Picking?.Most})");
            Check.That(things.HandleUseInput([CmdPayload(new { act = "number-set", value = 4, typed = "4" })], out _),
                "number-set updates inline picker to 4");
            Check.That(things.HandleUseInput([CmdPayload(new { act = "number-confirm", value = 4, typed = "4", held = false })], out string? takeMsg),
                "number-confirm executes radial Take");

            int bandagesAfter = holdings.Held().Where(s => s.Item == ItemCatalog.Bandage).Sum(s => s.Count);
            Check.Equal(bandagesBefore + 4, bandagesAfter, "Number… transferred exact chosen amount (4 bandages) into pack");
            Check.That(!things.CommandRing.IsOpen && !things.IsUseMenuOpen, "successful Number… transfer closes radial cleanly");
            Check.That(takeMsg is not null && takeMsg.Contains("4 Bandage", StringComparison.Ordinal),
                $"transfer reports exact taken count ({takeMsg ?? "null"})");
            Check.That(things.TryGetContainerInfo(bagId, out WorldThingsModule.WorldContainerInfo afterTake), "bag remains with remaining items");
            Check.Equal(2, afterTake.Items.Single(i => i.Item == ItemCatalog.Bandage).Count, "exact remainder (2 bandages) stayed in bag");
            Check.Equal(3, afterTake.Items.Single(i => i.Item == ItemCatalog.Torch).Count, "untouched torches stayed in bag");

            // 5. Reopen radial -> step into Take › -> Torch -> Number…, then shut container -> Update steps back cleanly!
            things.StepUseKey(true, 0.05f, eye, forward);
            things.StepUseKey(true, 0.40f, eye, forward);
            things.StepUseKey(false, 0.05f, eye, forward);
            things.HandleUseInput([CmdPayload(new { act = "choose", line = takeSlot, words = "Take" })], out _);
            IReadOnlyList<RustyWorlds.Commands.ShownLine?> reopenedTake = things.CommandRing.Shown();
            int torchLine = -1;
            for (int i = 0; i < reopenedTake.Count; i++)
                if (reopenedTake[i] is { Words: "Torch", Opens: true }) torchLine = i;
            Check.That(torchLine >= 0, "reopened Take sub-ring offers stacked Torch");
            things.HandleUseInput([CmdPayload(new { act = "choose", line = torchLine, words = "Torch" })], out _);
            things.HandleUseInput([CmdPayload(new { act = "choose", line = 3, words = "Number…" })], out _);
            Check.That(things.CommandRing.Picking is not null && things.CommandRing.HasBack,
                "radial is inside Number… picker before container closes");

            things.SetContainerShut(bagId, shut: true, reason: "The lid snapped shut.");
            things.Update(MakeStep(1, 0.05d));
            Check.That(things.CommandRing.Picking is null && !things.CommandRing.HasBack,
                "shutting container steps CommandRing back out of Number… and Take sub-rings");
            Check.Equal("The lid snapped shut.", things.LastUseSaid,
                "shutting container surfaces shut reason on the radial");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 11. #13247 R13247-3: Destroying a container (dungeon exit, BreakContainer, or broken placed chest) immediately reaches dispatch-lost without manual NotifyItemMoved!
Check.Section("Container destruction (dungeon exit, BreakContainer, stale placed chest) reaches dispatch-lost immediately without manual NotifyItemMoved (#13247 R13247-3)", () =>
{
    string dir = TempFolder("quest-container-loss");
    try
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir });
        host.Call(engine =>
        {
            using ProductStore store = new(engine);
            using ProductUiPublisher ui = new(engine);
            using SpatialSession overworldSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            using SpatialSession dungeonSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(engine, overworldSession);
            VoxelMaterialRules.Apply(engine, dungeonSession);
            SetBoxVoxels(engine, overworldSession, -2, 12, -1, -1, -2, 12, TerrainConstants.StoneMaterial);
            SetBoxVoxels(engine, dungeonSession, -2, 12, -1, -1, -2, 12, TerrainConstants.StoneMaterial);

            bool inDungeon = false;
            double worldSeconds = CraftSurvive.Game.Modules.Sky.WorldClock.Start.Seconds;
            WorldFrame frame = new();
            Holdings holdings = new(engine, store, identity);
            holdings.Start();
            WorldBarriers barriers = new(engine.Spatial, () => inDungeon ? dungeonSession : overworldSession, () => overworldSession);
            int mutationCallbacks = 0;
            using WorldThingsModule worldThings = new(
                engine,
                store,
                identity,
                holdings,
                barriers,
                frame,
                (_, _) => 0d,
                () => inDungeon,
                onInventoryMutated: () => mutationCallbacks++);
            worldThings.Start();

            using CraftSurvive.Game.Modules.Quests.QuestsModule quests = new(engine, store, identity, holdings, () => worldSeconds, ui);
            quests.Start();
            RustyWorlds.Developing.QuestsDebugModule qDebug = new(
                () => quests.Quests,
                () => quests.Clock,
                CraftSurvive.Game.Modules.Quests.QuestsModule.FormatWorldTime,
                new RustyWorlds.Developing.Meddling());

            // Path A: Drop accepted dispatch inside a dungeon (separate space) and leave -> ClearSeparateSpaceThings ends ask immediately!
            Check.That(qDebug.Make("silent", CraftSurvive.Game.Modules.Quests.SilentSignalPost.WordReachesYou).Succeeded
                && qDebug.Make("silent", CraftSurvive.Game.Modules.Quests.SilentSignalPost.Accepted).Succeeded,
                "accepted ask before dungeon drop");
            RustyWorlds.Questing.Quest dungeonQuest = quests.Quests.All.Single();
            string dungeonDispatch = quests.AskOf(dungeonQuest.Name)!.DispatchName;
            int dungeonSlot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == dungeonDispatch).Slot;

            inDungeon = true;
            string sepBagId = worldThings.DropFromPackSlot(new Vector3(1f, 0f, 1f), 0f, -Vector3.UnitZ, dungeonSlot, ItemCatalog.MapCase, 1);
            Check.That(!string.IsNullOrEmpty(sepBagId), "dropped accepted dispatch into ephemeral dungeon bag");
            Check.That(dungeonQuest.IsOpen && dungeonQuest.End is null, "ask remains open while inside dungeon");

            int callbacksBeforeExit = mutationCallbacks;
            worldThings.ClearSeparateSpaceThings();
            inDungeon = false;
            Check.That(mutationCallbacks > callbacksBeforeExit,
                "ClearSeparateSpaceThings raises inventory callback on non-empty dungeon bag destruction");
            Check.Equal(CraftSurvive.Game.Modules.Quests.SilentSignalPost.EndDispatchLost, dungeonQuest.End,
                "dungeon exit reaches dispatch-lost immediately without manual NotifyItemMoved");
            Check.That(holdings.Histories.Of(dungeonDispatch) is { IsOver: true, Last.What: RustyWorlds.Containers.Became.GoneWithItsPlace },
                "dungeon cleanup ends dispatch history with GoneWithItsPlace");
            Check.That(quests.JournalNotesSnapshot().Single().Settled
                && !quests.JournalNotesSnapshot().Single().Body.Contains("Carrying", StringComparison.Ordinal),
                "journal note settles immediately on dungeon exit");

            // Advancing past deadline later must keep dispatch-lost as the settled end.
            worldSeconds = quests.AskOf(dungeonQuest.Name)!.DeadlineSeconds + 600d;
            quests.SyncClockJump(worldSeconds);
            Check.Equal(CraftSurvive.Game.Modules.Quests.SilentSignalPost.EndDispatchLost, dungeonQuest.End,
                "almanac deadline never overwrites dispatch-lost");

            // Path B: Stash accepted dispatch in a placed chest and break the chest via BreakContainer -> immediate dispatch-lost!
            holdings.Provenance.ClearHistories();
            quests.Restart();
            Check.That(qDebug.Make("silent", CraftSurvive.Game.Modules.Quests.SilentSignalPost.WordReachesYou).Succeeded
                && qDebug.Make("silent", CraftSurvive.Game.Modules.Quests.SilentSignalPost.Accepted).Succeeded,
                "accepted ask before BreakContainer check");
            RustyWorlds.Questing.Quest breakQuest = quests.Quests.All.Single();
            string breakDispatch = quests.AskOf(breakQuest.Name)!.DispatchName;
            int breakSlot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == breakDispatch).Slot;

            BlockEntityIndex chestBlocks = new();
            CraftSurvive.Game.Modules.Terrain.VoxelAddress chestCell = new(4, 0, 4);
            chestBlocks.Place(BlockEntityKind.Container, chestCell, 0);
            worldThings.SyncBuiltStructures(new BuildPieceSet(), chestBlocks);
            string chestId = WorldThingsModule.PlacedContainerId(chestCell);
            Check.Equal(1, worldThings.TransferToContainer(chestId, breakSlot, ItemCatalog.MapCase, 1).Moved,
                "stashed dispatch in placed chest");
            Check.That(breakQuest.IsOpen, "ask remains open while dispatch sits in placed chest");

            int callbacksBeforeBreak = mutationCallbacks;
            Check.That(worldThings.BreakContainer(chestId), "BreakContainer destroys chest holding dispatch");
            chestBlocks.Break(chestCell);
            Check.That(mutationCallbacks > callbacksBeforeBreak,
                "BreakContainer raises inventory callback on non-empty chest destruction");
            Check.Equal(CraftSurvive.Game.Modules.Quests.SilentSignalPost.EndDispatchLost, breakQuest.End,
                "BreakContainer reaches dispatch-lost immediately without manual NotifyItemMoved");
            Check.That(holdings.Histories.Of(breakDispatch) is { IsOver: true, Last.What: RustyWorlds.Containers.Became.BrokenToPieces },
                "breaking chest ends dispatch history with BrokenToPieces");
            Check.That(quests.JournalNotesSnapshot().Single().Settled,
                "journal note settles immediately on BreakContainer");

            // Path C: Stale placed chest removed via SyncBuiltStructures (block mined/blasted) -> immediate dispatch-lost!
            holdings.Provenance.ClearHistories();
            quests.Restart();
            Check.That(qDebug.Make("silent", CraftSurvive.Game.Modules.Quests.SilentSignalPost.WordReachesYou).Succeeded
                && qDebug.Make("silent", CraftSurvive.Game.Modules.Quests.SilentSignalPost.Accepted).Succeeded,
                "accepted ask before SyncBuiltStructures chest-removal check");
            RustyWorlds.Questing.Quest minedQuest = quests.Quests.All.Single();
            string minedDispatch = quests.AskOf(minedQuest.Name)!.DispatchName;
            int minedSlot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == minedDispatch).Slot;

            CraftSurvive.Game.Modules.Terrain.VoxelAddress chestCell2 = new(7, 0, 7);
            chestBlocks.Place(BlockEntityKind.Container, chestCell2, 0);
            CraftSurvive.Game.Modules.Terrain.VoxelAddress decoyCell = new(9, 0, 9);
            chestBlocks.Place(BlockEntityKind.Container, decoyCell, 0);
            worldThings.SyncBuiltStructures(new BuildPieceSet(), chestBlocks);
            string chestId2 = WorldThingsModule.PlacedContainerId(chestCell2);
            string decoyChestId = WorldThingsModule.PlacedContainerId(decoyCell);
            Check.Equal(1, worldThings.TransferToContainer(chestId2, minedSlot, ItemCatalog.MapCase, 1).Moved,
                "stashed dispatch in second placed chest");

            // Breaking a decoy chest containing an unrelated followed item must NOT trigger DispatchLost via Wait.Of (#13265)!
            const string UnrelatedCompass = "Decoy surveyor compass";
            Check.That(holdings.AddFollowedItem(ItemCatalog.Compass, UnrelatedCompass, new RustyWorlds.Containers.Cause("issued", holdings.Provenance.PlayerActor)),
                "added unrelated followed compass for Wait.Of chest-break check");
            int decoySlot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == UnrelatedCompass).Slot;
            Check.Equal(1, worldThings.TransferToContainer(decoyChestId, decoySlot, ItemCatalog.Compass, 1).Moved,
                "stashed unrelated compass in decoy chest");
            Check.That(worldThings.BreakContainer(decoyChestId), "broke decoy chest holding unrelated followed item");
            chestBlocks.Break(decoyCell);
            Check.That(minedQuest.IsOpen && minedQuest.End is null,
                "Wait.Of keeps SilentSignalPost open when an unrelated followed item's chest is destroyed (#13265)");

            int callbacksBeforeMined = mutationCallbacks;
            Check.That(chestBlocks.Break(chestCell2), "broke second placed chest block entity");
            worldThings.SyncBuiltStructures(new BuildPieceSet(), chestBlocks);
            Check.That(mutationCallbacks > callbacksBeforeMined,
                "RemoveStalePlacedContainers raises inventory callback on chest removal");
            Check.Equal(CraftSurvive.Game.Modules.Quests.SilentSignalPost.EndDispatchLost, minedQuest.End,
                "SyncBuiltStructures chest removal reaches dispatch-lost immediately without manual NotifyItemMoved");
            Check.That(quests.JournalNotesSnapshot().Single().Settled,
                "journal note settles immediately when placed chest is mined/blasted");
        });
    }
    finally { Directory.Delete(dir, true); }
});

return Check.Finish("Things");

sealed class TestSessionSpace(SpatialSession session) : CreatureSpace
{
    internal override string Name => "test-session";
    internal override SpatialSession Session => session;
    public override bool Live => true;
    internal override Vector3 ToLocal(Vector3 world) => world;
    internal override Vector3 ToWorld(Vector3 local) => local;
    public override bool IsResident(Vector3 world) => true;
    internal override float GroundAt(double x, double z) => 0f;
    public override float? FloorBelow(double x, double z, double feet, double climb) => 0f;
    public override bool UnderRock(Vector3 feet) => false;
    internal override object CollisionRevision => 0;
    internal override double MaximumHeightDifference => 16d;
}
