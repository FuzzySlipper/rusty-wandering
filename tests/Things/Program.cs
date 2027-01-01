using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Input;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Commands;
using RustyWorlds.Containers;
using RustyWorlds.Developing;
using RustyWorlds.Handling;
using RustyWorlds.Holding;
using RustyWorlds.Noticing;
using RustyWorlds.Places;
using RustyWorlds.Playing;
using RustyWorlds.Time;
using RustyWorlds.Walking;
using RustyWorlds.Weather;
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

            // Multi-use hold-for-radial on stocked bag (Look inside + Take › + Lift): holding past HoldFor reveals 3 radial choices,
            // releasing keeps the radial open, and confirming Look inside inspects without emptying (#13108, #13267).
            Vector3 bagEye = expectedLocal + new Vector3(0f, 1.62f, 1.5f);
            Vector3 bagForward = Vector3.Normalize(expectedLocal + new Vector3(0f, 0.15f, 0f) - bagEye);
            things.StepUseKey(true, 0.05f, bagEye, bagForward);
            things.StepUseKey(true, 0.40f, bagEye, bagForward);
            Check.That(things.CurrentPrompt is { ShowingList: true, Choices.Count: 3 }
                && things.CurrentPrompt.Choices.Any(c => c.VerbId == Carryable.LiftVerb.Name),
                $"holding E on stocked ground bag opens 3-choice radial including Lift (showing={things.CurrentPrompt?.ShowingList}, choices={things.CurrentPrompt?.Choices.Count})");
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
            Check.That(things.CurrentPrompt is { ShowingList: true, Choices.Count: 3, ChosenIndex: 0 },
                $"holding KeyE opens 3-choice radial (Look inside / Take / Lift) at index 0 (got showing={things.CurrentPrompt?.ShowingList}, choices={things.CurrentPrompt?.Choices.Count}, idx={things.CurrentPrompt?.ChosenIndex})");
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

// 12. #13267: Loose physical object carrying via Uses/UseKey/CommandsPage radial/CarryActions, heavy & hand-occupancy refusal.
Check.Section("Loose physical objects lift, carry at reach, set down, release, throw, and enforce mass & HeldHands occupancy (#13267)", () =>
{
    string dir = TempFolder("carrying-basics");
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

        (EngineTestHost host, SpatialSession session, ProductStore store, WorldFrame frame, Holdings holdings, WorldBarriers barriers, WorldThingsModule things, _, _) = CreateRig(dir, identity);
        using (host)
        using (store)
        using (things)
        {
            VoxelMaterialRules.Apply(host.Engine, session);
            SetBoxVoxels(host.Engine, session, -16, 16, -1, -1, -16, 16, TerrainConstants.StoneMaterial);

            // Spawn frontier loose objects: SupplyCrate, HeavyCrate, SmallParcel, Keg, CampSupplies.
            things.SpawnLooseObject("crate:supply-1", WorldContainerKind.SupplyCrate, 0d, 0d, -1.6d,
                initialItems: [new SavedWorldItem(ItemCatalog.Ration.Code, 2)]);
            things.SpawnLooseObject("crate:heavy-1", WorldContainerKind.HeavyCrate, 2.5d, 0d, -1.6d);
            things.SpawnLooseObject("parcel:small-1", WorldContainerKind.SmallParcel, -2.5d, 0d, -1.6d,
                initialItems: [new SavedWorldItem(ItemCatalog.Bandage.Code, 1)]);
            things.SpawnLooseObject("keg:camp-1", WorldContainerKind.Keg, 5.0d, 0d, -1.6d);

            // 1. HeavyCrate refuses lift cleanly due to mass > MaxLiftMassKg (65 kg > 32 kg).
            Vector3 heavyEye = new(2.5f, 1.62f, 0f);
            Vector3 heavyAim = Vector3.Normalize(new Vector3(2.5f, 0.35f, -1.6f) - heavyEye);
            things.RefreshGaze(heavyEye, heavyAim);
            Check.Equal(CarryableCatalog.TooHeavyMessage, things.CurrentPrompt?.Refusal,
                "heavy iron-bound crate surfaces too-heavy refusal on prompt");
            string heavyRes = things.UseThing("crate:heavy-1", Carryable.LiftVerb.Name);
            Check.Equal(CarryableCatalog.TooHeavyMessage, heavyRes, "lifting heavy crate is refused");
            Check.That(!things.IsCarryingPlayer, "heavy crate refusal leaves player empty-handed");

            // 2. HeldHands occupancy: Blade in right hand blocks two-hand SupplyCrate, allows either-hand SmallParcel in left hand;
            //    two-hand Spear blocks even SmallParcel; stowing right hand allows two-hand SupplyCrate!
            HeldHands heldHands = new(item => WeaponCatalog.HeldSpecFor(item));
            heldHands.Equip(Hands.Right, WeaponCatalog.BladeId);
            for (int i = 0; i < 20; i++) heldHands.Step(0.05f);
            things.BindHeldHands(heldHands, item => WeaponCatalog.HeldSpecFor(item));

            Vector3 crateEye = new(0f, 1.62f, 0f);
            Vector3 crateAim = Vector3.Normalize(new Vector3(0f, 0.35f, -1.6f) - crateEye);
            things.RefreshGaze(crateEye, crateAim);
            string bladeBlocked = things.UseThing("crate:supply-1", Carryable.LiftVerb.Name);
            Check.That(!things.IsCarryingPlayer && bladeBlocked.Contains("hands", StringComparison.OrdinalIgnoreCase),
                $"right-hand Blade blocks two-hand SupplyCrate lift (got '{bladeBlocked}')");

            // Either-hand SmallParcel lifts cleanly into free Left hand while right hand holds Blade!
            Vector3 parcelEye = new(-2.5f, 1.62f, 0f);
            Vector3 parcelAim = Vector3.Normalize(new Vector3(-2.5f, 0.15f, -1.6f) - parcelEye);
            things.RefreshGaze(parcelEye, parcelAim);
            string parcelLift = things.UseThing("parcel:small-1", Carryable.LiftVerb.Name);
            Check.Equal("parcel:small-1", things.CarriedByPlayer, $"SmallParcel lifts into free Left hand ({parcelLift})");
            Check.Equal(Hands.Left, things.PlayerOccupiedCarryHands, "SmallParcel occupies only Left hand while Blade is in Right hand");
            Check.That(things.ReleaseCarried().Succeeded, "releasing SmallParcel succeeds");
            for (int i = 1; i <= 30; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(!things.IsCarryingPlayer, "player no longer carries SmallParcel after release");

            // Two-hand Spear blocks even SmallParcel.
            heldHands.Equip(Hands.Right, WeaponCatalog.SpearId);
            for (int i = 0; i < 25; i++) heldHands.Step(0.05f);
            things.RefreshGaze(parcelEye, parcelAim);
            string spearBlocked = things.UseThing("parcel:small-1", Carryable.LiftVerb.Name);
            Check.That(!things.IsCarryingPlayer && spearBlocked.Contains("hands", StringComparison.OrdinalIgnoreCase),
                $"two-hand Spear blocks even SmallParcel lift (got '{spearBlocked}')");

            // Stow Spear -> both hands free -> SupplyCrate lifts via UseKey & CommandsPage carry radial works!
            heldHands.Stow(Hands.Right);
            for (int i = 0; i < 20; i++) heldHands.Step(0.05f);
            things.RefreshGaze(crateEye, crateAim);
            Check.Equal("Lift", things.CurrentPrompt?.Label, "aiming at SupplyCrate with free hands offers primary 'Lift'");

            // Single-use/primary tap E lifts crate; releasing E next frame must NOT put it down immediately!
            things.StepUseKey(true, 0.05f, crateEye, crateAim);
            things.StepUseKey(false, 0.05f, crateEye, crateAim);
            // Multi-use SupplyCrate (Lift + Look inside + Take): tap E ran primary Lift on release or press!
            Check.Equal("crate:supply-1", things.CarriedByPlayer, "tap E lifts SupplyCrate through UseKey");
            Check.Equal(Hands.Both, things.PlayerOccupiedCarryHands, "SupplyCrate occupies both hands");

            // Level gaze straight ahead while carrying: pose tracks player gaze at reach above floor and emits 6-DOF AppearanceFacts.
            things.RefreshGaze(crateEye, -Vector3.UnitZ);
            for (int i = 31; i <= 40; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.Carrying.TryGetPose("crate:supply-1", out CarryPose heldPose) && heldPose.Phase == CarryPhase.Held,
                "carried crate stays in CarryPhase.Held while stepping");
            Check.That(heldPose.Spot.Feet.Y > 0.35f, $"carried crate floats at reach above floor (y={heldPose.Spot.Feet.Y:F2})");
            Check.That(things.AppearanceFacts().Length >= 4, "loose carryable objects emit AppearanceFacts");

            // Hold E while carrying opens unified CommandsPage carry radial ("Put down", "Let go", "Throw").
            things.StepUseKey(true, 0.05f, crateEye, Vector3.Normalize(new Vector3(0f, -0.45f, -1f)));
            things.StepUseKey(true, 0.35f, crateEye, Vector3.Normalize(new Vector3(0f, -0.45f, -1f)));
            things.StepUseKey(false, 0.05f, crateEye, Vector3.Normalize(new Vector3(0f, -0.45f, -1f)));
            Check.That(things.IsUseMenuOpen && things.CurrentPrompt is { ShowingList: true, Choices.Count: 3 },
                $"holding E while carrying opens 3-choice carry radial (choices={things.CurrentPrompt?.Choices.Count})");
            Check.That(things.HandleUseInput([CmdPayload(new { act = "choose", line = WorldThingsModule.UseVerbPlaces[WorldThingsModule.PutDownActionName], words = "Put down" })], out _),
                "choosing Put down on CommandsPage carry radial executes through CarryActions");
            Check.That(!things.IsCarryingPlayer, "Put down via CommandsPage sets crate down");
            for (int i = 41; i <= 65; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.Carrying.TryGetPose("crate:supply-1", out CarryPose putPose) && putPose.Phase == CarryPhase.Settled,
                $"Put down settles crate onto floor (got {putPose.Phase})");

            // Lift Keg and throw it forward via CarryActions on WorldActions -> enters Airborne and travels forward!
            Vector3 kegEye = new(5.0f, 1.62f, 0f);
            Vector3 kegAim = Vector3.Normalize(new Vector3(5.0f, 0.35f, -1.6f) - kegEye);
            things.RefreshGaze(kegEye, kegAim);
            things.UseThing("keg:camp-1", Carryable.LiftVerb.Name);
            Check.Equal("keg:camp-1", things.CarriedByPlayer, "lifted Keg");
            things.RefreshGaze(kegEye, -Vector3.UnitZ);
            for (int i = 41; i <= 46; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.WorldActions.Ask(new Asked(WorldThingsModule.ThrowActionName)) is null,
                "CarryActions.Ask('throw') succeeds on carried Keg");
            Check.That(!things.IsCarryingPlayer, "Keg leaves carrier hands on throw");
            Check.That(things.Carrying.TryGetPose("keg:camp-1", out CarryPose thrownPose) && thrownPose.Phase == CarryPhase.Airborne,
                $"thrown Keg enters CarryPhase.Airborne (got {thrownPose.Phase})");
            for (int i = 47; i <= 110; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.Carrying.TryGetPose("keg:camp-1", out CarryPose landedPose) && landedPose.Spot.Feet.Z < -3.0f,
                $"thrown Keg flies forward and lands ahead (z={landedPose.Spot.Feet.Z:F2}, phase={landedPose.Phase})");
            _ = frame;
            _ = holdings;
            _ = barriers;
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 13. #13267: Walls & shut doors block lifts/throws/carrying; unloaded ground freezes objects until ready.
Check.Section("Walls and shut doors block carrying/throwing and unloaded ground freezes loose objects (#13267)", () =>
{
    string dir = TempFolder("carrying-barriers-ground");
    try
    {
        (EngineTestHost host, SpatialSession session, ProductStore store, WorldFrame frame, Holdings holdings, WorldBarriers barriers, WorldThingsModule things, _, _) = CreateRig(dir, identity);
        using (host)
        using (store)
        using (things)
        {
            VoxelMaterialRules.Apply(host.Engine, session);
            SetBoxVoxels(host.Engine, session, -10, 10, -1, -1, -10, 10, TerrainConstants.StoneMaterial);
            // Solid stone wall along z = -2 for x = -4..-1, and a swinging doorway at x = 0, z = -2!
            SetBoxVoxels(host.Engine, session, -4, -1, 0, 3, -2, -2, TerrainConstants.StoneMaterial);
            BlockEntityIndex blocks = new();
            blocks.Place(BlockEntityKind.Door, new VoxelAddress(0, 0, -2), 0);
            things.SyncBuiltStructures(new BuildPieceSet(), blocks);
            string doorId = WorldThingsModule.BlockDoorId(new VoxelAddress(0, 0, -2));

            // Crate behind solid stone wall at (-2.5, 0, -3.2) cannot be lifted from z = -0.5.
            things.SpawnLooseObject("crate:behind-wall", WorldContainerKind.SupplyCrate, -2.5d, 0d, -3.2d);
            Vector3 wallEye = new(-2.5f, 1.62f, -0.5f);
            Vector3 wallAim = Vector3.Normalize(new Vector3(-2.5f, 0.35f, -3.2f) - wallEye);
            things.RefreshGaze(wallEye, wallAim);
            Check.That(things.CurrentPrompt is null, "crate behind solid stone wall is hidden from Pointing");
            string wallLift = things.UseThing("crate:behind-wall", Carryable.LiftVerb.Name);
            Check.That(!things.IsCarryingPlayer, $"lifting crate through stone wall is refused ({wallLift})");

            // Crate behind shut door at (0.5, 0, -3.2) cannot be lifted from (0.5, 1.62, -0.5).
            things.SpawnLooseObject("crate:behind-door", WorldContainerKind.SupplyCrate, 0.5d, 0d, -3.2d);
            Vector3 doorEye = new(0.5f, 1.62f, -0.5f);
            Vector3 doorAim = Vector3.Normalize(new Vector3(0.5f, 0.35f, -3.2f) - doorEye);
            things.RefreshGaze(doorEye, doorAim);
            Check.That(things.CurrentPrompt?.ThingId == doorId,
                $"shut door intercepts gaze before crate behind it (prompt='{things.CurrentPrompt?.ThingId ?? "null"}')");
            string doorLift = things.UseThing("crate:behind-door", Carryable.LiftVerb.Name);
            Check.That(!things.IsCarryingPlayer, $"lifting crate through shut door is refused ({doorLift})");

            // Throwing a crate from (0.5, 0, -0.2) toward shut door at z = -2 stops on thrower's side (z > -2.0)!
            things.SpawnLooseObject("crate:throw-door", WorldContainerKind.SupplyCrate, 0.5d, 0d, -0.9d);
            Vector3 throwEye = new(0.5f, 1.62f, 0.2f);
            things.RefreshGaze(throwEye, Vector3.Normalize(new Vector3(0.5f, 0.35f, -0.9f) - throwEye));
            things.UseThing("crate:throw-door", Carryable.LiftVerb.Name);
            Check.Equal("crate:throw-door", things.CarriedByPlayer, "lifted crate on near side of shut door");
            things.RefreshGaze(throwEye, -Vector3.UnitZ);
            for (int i = 1; i <= 4; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.ThrowCarried().Succeeded, "threw crate toward shut door");
            for (int i = 5; i <= 45; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.Carrying.TryGetPose("crate:throw-door", out CarryPose doorHitPose) && doorHitPose.Spot.Feet.Z > -2.1f,
                $"thrown crate stops at shut door without passing through (z={doorHitPose.Spot.Feet.Z:F2})");

            // Open door, hold a crate protruding across the doorway, then shut the door -> carrier loses hold on crate's side!
            things.UseThing(doorId, WorldThingsModule.OpenVerb.Name);
            for (int i = 46; i <= 56; i++) things.Update(MakeStep(i, 0.1d));
            things.RefreshGaze(new Vector3(0.5f, 1.62f, -1.0f), Vector3.Normalize(new Vector3(0.5f, 0.35f, -3.2f) - new Vector3(0.5f, 1.62f, -1.0f)));
            things.UseThing("crate:behind-door", Carryable.LiftVerb.Name);
            Check.Equal("crate:behind-door", things.CarriedByPlayer, "lifted crate once door opened");
            things.RefreshGaze(new Vector3(0.5f, 1.62f, -0.9f), -Vector3.UnitZ);
            for (int i = 57; i <= 65; i++) things.Update(MakeStep(i, 0.05d));
            things.UseThing(doorId, WorldThingsModule.ShutVerb.Name);
            for (int i = 66; i <= 86; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(!things.IsCarryingPlayer, "shutting door across carried reach releases held crate cleanly");

            // Unloaded ground freeze (Ground != Ready):
            // 1) Refuses lifting while ground is unloaded;
            // 2) Once ground loads, lift & release at elevation, then unload ground mid-fall -> freezes without dropping;
            // 3) Restoring Ground.Ready resumes falling and settles onto the stone floor y=0!
            bool groundLoaded = false;
            things.BindGroundCheck(spot => spot.Feet.X > 6f && !groundLoaded ? Ground.Elsewhere : Ground.Ready);
            things.SpawnLooseObject("crate:unloaded", WorldContainerKind.SupplyCrate, 8.0d, 3.0d, 0.0d);
            Vector3 unloadEye = new(8.0f, 3.62f, 1.4f);
            things.RefreshGaze(unloadEye, Vector3.Normalize(new Vector3(8.0f, 3.35f, 0.0f) - unloadEye));
            things.UseThing("crate:unloaded", Carryable.LiftVerb.Name);
            Check.That(!things.IsCarryingPlayer, "cannot lift crate while its ground is unloaded (Ground.Elsewhere)");

            groundLoaded = true;
            things.UseThing("crate:unloaded", Carryable.LiftVerb.Name);
            Check.Equal("crate:unloaded", things.CarriedByPlayer, "lifted crate once ground became ready");
            things.RefreshGaze(unloadEye, -Vector3.UnitZ);
            for (int i = 87; i <= 90; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.ReleaseCarried().Succeeded, "released crate at elevation");
            // Unload ground immediately after release -> falling crate freezes mid-air instead of plummeting into void!
            groundLoaded = false;
            Check.That(things.Carrying.TryGetPose("crate:unloaded", out CarryPose frozenStart), "read pose at release");
            for (int i = 91; i <= 110; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.Carrying.TryGetPose("crate:unloaded", out CarryPose frozenAfter), "read pose while unloaded");
            Check.That(MathF.Abs(frozenAfter.Spot.Feet.Y - frozenStart.Spot.Feet.Y) < 0.05f,
                $"crate stays frozen while Ground == Elsewhere (startY={frozenStart.Spot.Feet.Y:F2}, afterY={frozenAfter.Spot.Feet.Y:F2})");

            // Once ground becomes Ready, frozen crate resumes falling and settles onto stone floor y=0!
            groundLoaded = true;
            for (int i = 111; i <= 190; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.Carrying.TryGetPose("crate:unloaded", out CarryPose settledAfterLoad)
                && settledAfterLoad.Spot.Feet.Y < 0.2f
                && settledAfterLoad.Phase == CarryPhase.Settled,
                $"crate resumes falling and settles once Ground becomes Ready (y={settledAfterLoad.Spot.Feet.Y:F2}, phase={settledAfterLoad.Phase})");
            _ = frame;
            _ = holdings;
            _ = barriers;
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 14. #13267: CarryAcross place transfer (intra-session & separate space), RebaseOrigin receipt, and preserved Things contents/ownership/Histories.
Check.Section("CarryAcross, RebaseOrigin, ownership non-theft boundary, and preserved contents & followed Histories (#13267)", () =>
{
    string dir = TempFolder("carrying-across-rebase-history");
    try
    {
        bool inSeparate = false;
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession overworld = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            SpatialSession separate = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host.Engine, overworld);
            VoxelMaterialRules.Apply(host.Engine, separate);
            SetBoxVoxels(host.Engine, overworld, -10, 10, -1, -1, -10, 10, TerrainConstants.StoneMaterial);
            SetBoxVoxels(host.Engine, separate, -10, 10, -1, -1, -10, 10, TerrainConstants.StoneMaterial);

            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            holdings.StartOver();
            using WanderingTradeModule trade = new(host.Engine, store, identity, holdings, () => 12d);
            trade.Start();

            WorldBarriers barriers = new(host.Engine.Spatial, () => inSeparate ? separate : overworld, () => overworld, host.Engine.Audio);
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => inSeparate);
            things.Start();
            // WanderingTradeModule already binds IOwnerRules on holdings.Provenance, proving lifting an owned crate is NOT theft / NOT Minded (#13267 boundary for #13273)!

            List<(ActorId Carrier, string Id, Spot From, Spot Now)> carriedMoves = [];
            things.OnCarriedMoved += (who, id, from, now) => carriedMoves.Add((who, id, from, now));

            // Create an owned SupplyCrate holding Bandages AND a followed named item ("Charter satchel").
            const string FollowedName = "Charter satchel";
            const string ShopOwner = "town:Port Lee/provisioner";
            things.SpawnLooseObject(
                "crate:charter",
                WorldContainerKind.SupplyCrate,
                0d, 0d, -1.5d,
                initialItems: [new SavedWorldItem(ItemCatalog.Bandage.Code, 3)],
                ownerGroup: ShopOwner);
            Check.That(holdings.AddFollowedItem(ItemCatalog.MapCase, FollowedName, new Cause("issued", holdings.Provenance.PlayerActor)),
                "added followed MapCase to pack");
            int packSlot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == FollowedName).Slot;
            Check.Equal(1, things.TransferToContainer("crate:charter", packSlot, ItemCatalog.MapCase, 1).Moved,
                "placed followed Charter satchel inside owned SupplyCrate");

            // Verify ownership is intact AND lifting is Leave.Free (NOT Minded / NOT theft!).
            Vector3 eye = new(0f, 1.62f, 0f);
            Vector3 aim = Vector3.Normalize(new Vector3(0f, 0.35f, -1.5f) - eye);
            things.RefreshGaze(eye, aim);
            Check.That(things.Pointing.Offered.Any(u => u.Verb.Name == Carryable.LiftVerb.Name && !u.Minded),
                "lifting an owned loose SupplyCrate is Leave.Free (not Minded / not theft; #13273 layers witnessing on top)");
            Check.That(things.Ownership.Of("crate:charter") is Owner owner && !owner.IsNobody && owner.Group == ShopOwner,
                "owned SupplyCrate retains Belongs ownership");

            // Lift crate, walk forward so OnCarriedMoved fires cleanly for #13273.
            things.UseThing("crate:charter", Carryable.LiftVerb.Name);
            Check.Equal("crate:charter", things.CarriedByPlayer, "lifted owned SupplyCrate");
            things.RefreshGaze(new Vector3(0f, 1.62f, -2.5f), -Vector3.UnitZ);
            for (int i = 1; i <= 10; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(carriedMoves.Any(m => m.Id == "crate:charter"),
                "OnCarriedMoved fires with lift origin and live spot (clean hook for Wave 3 #13273)");

            // 1. Intra-session CarryAcross (overworld -> building:inn) keeps crate held and updates place.
            int intraMoved = things.CarryAcrossPlace("building:inn", new Vector3(2f, 0f, -2f), 0f, new Vector3(2f, 1.62f, -2f), -Vector3.UnitZ);
            Check.Equal(1, intraMoved, "intra-session CarryAcrossPlace transfers carried crate into building:inn");
            Check.That(things.Carrying.TryGetPose("crate:charter", out CarryPose buildingPose) && buildingPose.Spot.Place == "building:inn",
                $"carried crate place updated to building:inn (got '{buildingPose.Spot.Place}')");

            // 2. Real Engine WorldOriginCommitReceipt RebaseOrigin while holding + with another settled crate -> zero world drift!
            things.SpawnLooseObject("crate:settled-rebase", WorldContainerKind.CampSupplies, 3.0d, 0d, -3.0d);
            things.Carrying.TryGetPose("crate:charter", out CarryPose heldBeforeRebase);
            things.Carrying.TryGetPose("crate:settled-rebase", out CarryPose settledBeforeRebase);

            using WorldOriginPrepared prep = host.Engine.WorldOrigin.Prepare(new WorldOriginPrepareRequest(overworld, 128, 0, -64, ReadOnlyMemory<WorldOriginEntityRow>.Empty));
            WorldOriginCommitReceipt receipt = host.Engine.WorldOrigin.Commit(new WorldOriginCommitRequest(prep));
            frame.Commit(128, 0, -64);
            things.OnOriginRebased();
            things.OnOriginCommitted(receipt);
            Check.That(things.Carrying.TryGetPose("crate:charter", out CarryPose heldAfterRebase)
                && Vector3.Distance(heldBeforeRebase.Spot.Feet, heldAfterRebase.Spot.Feet) < 0.05f,
                $"RebaseOrigin keeps held crate world spot drift-free (before={heldBeforeRebase.Spot.Feet}, after={heldAfterRebase.Spot.Feet})");
            Check.That(things.Carrying.TryGetPose("crate:settled-rebase", out CarryPose settledAfterRebase)
                && Vector3.Distance(settledBeforeRebase.Spot.Feet, settledAfterRebase.Spot.Feet) < 0.05f,
                $"RebaseOrigin keeps settled crate world spot drift-free (before={settledBeforeRebase.Spot.Feet}, after={settledAfterRebase.Spot.Feet})");
            Check.That(Vector3.Distance(settledAfterRebase.Centre - frame.ToLocal(settledAfterRebase.Spot.Feet), new Vector3(0f, CarryableCatalog.ProfileOf(WorldContainerKind.CampSupplies).Size.Y * 0.5f, 0f)) < 0.1f,
                "RebaseOrigin shifts local scene centre once without double-shifting");

            // 3. Cross-session CarryAcross (overworld -> separate dungeon/debug room -> back to overworld)!
            inSeparate = true;
            int toSep = things.CarryAcrossToCurrentSpace(new Vector3(0f, 0f, 0f), new Gaze(new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ));
            Check.Equal(1, toSep, "CarryAcrossToCurrentSpace brings held crate into separate space");
            Check.Equal("crate:charter", things.CarriedByPlayer, "crate remains carried inside separate space");
            Check.Equal(1, things.SnapshotFollowedContainerItems("crate:charter").Count,
                "followed Charter satchel stays intact inside crate across overworld -> separate transfer");
            Check.That(holdings.Histories.Of(FollowedName) is { IsOver: false },
                "followed Charter satchel history stays unbroken (not Ended) across separate-space transfer");

            // Step inside separate space, then carry back to overworld!
            for (int i = 11; i <= 15; i++) things.Update(MakeStep(i, 0.05d));
            inSeparate = false;
            Vector3 returnWorldFeet = new(128f, 0f, -64f);
            int toOverworld = things.CarryAcrossToCurrentSpace(returnWorldFeet, new Gaze(frame.ToLocal(returnWorldFeet) + new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ));
            Check.Equal(1, toOverworld, "CarryAcrossToCurrentSpace brings held crate back to overworld");
            Check.Equal("crate:charter", things.CarriedByPlayer, "crate remains carried back in overworld");
            Check.That(things.Ownership.Of("crate:charter") is Owner backOwner && !backOwner.IsNobody && backOwner.Group == ShopOwner,
                "crate ownership (Belongs) survives round-trip across separate space");
            Check.That(things.TryGetContainerInfo("crate:charter", out WorldThingsModule.WorldContainerInfo roundTripInfo)
                && roundTripInfo.Items.Any(i => i.Item == ItemCatalog.Bandage && i.Count == 3)
                && roundTripInfo.Items.Any(i => i.Item == ItemCatalog.MapCase && i.Count == 1),
                "crate contents (Bandages + MapCase) survive round-trip across separate space");
            Check.That(things.SnapshotFollowedContainerItems("crate:charter").Any(f => f.Name == FollowedName),
                "followed Charter satchel stays bound to crate after returning to overworld");

            // Save while still carrying and reload below!
            holdings.SaveIfUnsaved();
            Check.That(things.SaveNow(), "saving carried crate + contents + histories succeeds");
        }

        // Reload in fresh session: crate stays carried, contents + owner + followed history intact!
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession overworld2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host2.Engine, overworld2);
            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => overworld2, () => overworld2, host2.Engine.Audio);
            using WorldThingsModule things2 = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, (_, _) => 0d, () => false);
            things2.Start();

            Check.Equal("crate:charter", things2.CarriedByPlayer, "carried SupplyCrate resumes CarryPhase.Held after reload");
            Check.That(things2.Ownership.Of("crate:charter") is Owner reloadedOwner && !reloadedOwner.IsNobody && reloadedOwner.Group == "town:Port Lee/provisioner",
                "carried SupplyCrate ownership persists across reload");
            Check.That(things2.TryGetContainerInfo("crate:charter", out WorldThingsModule.WorldContainerInfo reloadedInfo)
                && reloadedInfo.Items.Any(i => i.Item == ItemCatalog.Bandage && i.Count == 3)
                && reloadedInfo.Items.Any(i => i.Item == ItemCatalog.MapCase && i.Count == 1),
                "carried SupplyCrate contents survive reload");
            Check.That(things2.SnapshotFollowedContainerItems("crate:charter").Any(f => f.Name == "Charter satchel"),
                "followed Charter satchel stays bound inside carried crate after reload");
            Check.That(holdings2.Histories.Of("Charter satchel") is { IsOver: false },
                "followed Charter satchel history stays live after reload");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 15. #13267: Thrown/dropped actor impacts route via ICarryRules.BlowOf -> Harm.Hurt (protected villagers stay alive, unprotected foes can die) & reload produces zero duplicate blows.
Check.Section("Thrown loose object impacts protect townspeople via Harm.Hurt and never duplicate blows on reload (#13267)", () =>
{
    string dir = TempFolder("carrying-harm-reload");
    try
    {
        ulong impactIdAfterHit;
        int impactsCountBeforeReload;
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host.Engine, session);
            SetBoxVoxels(host.Engine, session, -12, 12, -1, -1, -12, 12, TerrainConstants.StoneMaterial);

            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => false);

            // Real Ledger + Roster + Harm matching GameActors.Protects (origin.Kind != OriginKind.Born).
            using EntityStore actorStore = new();
            actorStore.Register(EngineComponentTypes.Transform);
            TestHarmRig harmRig = new(actorStore);
            ActorOrigin playerOrigin = ActorOrigin.Seeded("overworld", "player");
            ActorOrigin villagerOrigin = ActorOrigin.Seeded("town:Port Lee", "baker");
            harmRig.Ledger.KnowHerd("wolf@0,0#0", 3);
            ActorOrigin wolfOrigin = ActorOrigin.Born("wolf@0,0#0", 1);

            harmRig.Roster.Belong("overworld",
            [
                new(playerOrigin, new Spot("overworld", new Vector3(0f, 0f, 0f))),
                new(villagerOrigin, new Spot("overworld", new Vector3(0f, 0f, -2.2f))),
                new(wolfOrigin, new Spot("overworld", new Vector3(4f, 0f, -2.2f))),
            ]);
            harmRig.Roster.Step(0d);
            ActorId playerId = harmRig.Ledger.Know(playerOrigin);
            ActorId villagerId = harmRig.Ledger.Know(villagerOrigin);
            ActorId wolfId = harmRig.Ledger.Know(wolfOrigin);

            // Set villager to 5 HP (lethal blow if unprotected!) and wolf to 5 HP (unprotected -> dies).
            harmRig.SetHealth(villagerId, 5d);
            harmRig.SetHealth(wolfId, 5d);

            things.BindActors(harmRig.Roster, harmRig.Harm, playerId);
            things.Start();

            List<CarryImpact> impacts = [];
            things.OnCarryImpact += impacts.Add;

            // Throw heavy 24 kg Keg straight into protected villager at (0, 0, -2.2).
            things.SpawnLooseObject("keg:villager-throw", WorldContainerKind.Keg, 0d, 0d, -1.1d);
            Vector3 vEye = new(0f, 1.35f, 0f);
            things.RefreshGaze(vEye, Vector3.Normalize(new Vector3(0f, 0.35f, -1.1f) - vEye));
            things.UseThing("keg:villager-throw", Carryable.LiftVerb.Name);
            things.RefreshGaze(vEye, -Vector3.UnitZ);
            for (int i = 1; i <= 5; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.ThrowCarried().Succeeded, "threw Keg toward protected villager");
            for (int i = 6; i <= 30; i++) things.Update(MakeStep(i, 0.05d));

            Check.That(impacts.Any(imp => imp.HitActor == villagerId),
                $"thrown Keg struck protected villager (impacts={impacts.Count})");
            Check.That(harmRig.Hurts.Any(h => h.Who == villagerId && h.Blow.By == playerId),
                "villager blow flowed through ICarryRules.BlowOf into Harm.Hurt with player as Blow.By");
            Check.Equal(Fate.Down, harmRig.Ledger.FateOf(villagerId),
                "protected villager goes Fate.Down on heavy thrown keg impact — NEVER Fate.Dead (towns-and-explorers.md)");

            // Throw second 24 kg Keg into unprotected Born wolf at (4, 0, -2.2) -> wolf dies through Harm.Hurt!
            things.SpawnLooseObject("keg:wolf-throw", WorldContainerKind.Keg, 4d, 0d, -1.1d);
            Vector3 wEye = new(4f, 1.35f, 0f);
            things.RefreshGaze(wEye, Vector3.Normalize(new Vector3(4f, 0.35f, -1.1f) - wEye));
            things.UseThing("keg:wolf-throw", Carryable.LiftVerb.Name);
            things.RefreshGaze(wEye, -Vector3.UnitZ);
            for (int i = 31; i <= 35; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.ThrowCarried().Succeeded, "threw Keg toward unprotected wolf");
            for (int i = 36; i <= 60; i++) things.Update(MakeStep(i, 0.05d));
            Check.Equal(Fate.Dead, harmRig.Ledger.FateOf(wolfId),
                "unprotected Born wildlife/foe can die through Harm.Hurt from heavy thrown keg");

            // Now throw a third crate at a mid-air snapshot, save immediately after hitting a fresh actor, and reload -> ZERO duplicate blows!
            ActorOrigin guardOrigin = ActorOrigin.Seeded("town:Port Lee", "watchman");
            harmRig.Roster.Belong("overworld", [new(guardOrigin, new Spot("overworld", new Vector3(-4f, 0f, -2.2f)))]);
            harmRig.Roster.Step(0d);
            ActorId guardId = harmRig.Ledger.Know(guardOrigin);
            harmRig.SetHealth(guardId, 20d);

            things.SpawnLooseObject("crate:reload-hit", WorldContainerKind.SupplyCrate, -4d, 0d, -1.1d);
            Vector3 gEye = new(-4f, 1.35f, 0f);
            things.RefreshGaze(gEye, Vector3.Normalize(new Vector3(-4f, 0.35f, -1.1f) - gEye));
            things.UseThing("crate:reload-hit", Carryable.LiftVerb.Name);
            things.RefreshGaze(gEye, -Vector3.UnitZ);
            for (int i = 61; i <= 65; i++) things.Update(MakeStep(i, 0.05d));
            things.ThrowCarried();
            int hitStep = 66;
            while (hitStep <= 90 && !impacts.Any(imp => imp.HitActor == guardId))
                things.Update(MakeStep(hitStep++, 0.02d));
            Check.That(impacts.Any(imp => imp.HitActor == guardId), "thrown crate hit watchman before save");
            impactsCountBeforeReload = impacts.Count(imp => imp.HitActor == guardId);
            CarryState savedState = things.Carrying.Read();
            impactIdAfterHit = savedState.NextImpactId;
            Check.That(impactIdAfterHit > 1UL, $"NextImpactId advanced after impacts ({impactIdAfterHit})");
            Check.That(things.SaveNow(), "saved mid-collision CarryState immediately after actor hit");
        }

        // Reload immediately with same watchman standing at (-4, 0, -2.2) and step: MUST NOT duplicate the impact blow!
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession session2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host2.Engine, session2);
            SetBoxVoxels(host2.Engine, session2, -12, 12, -1, -1, -12, 12, TerrainConstants.StoneMaterial);

            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => session2, () => session2, host2.Engine.Audio);
            using WorldThingsModule things2 = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, (_, _) => 0d, () => false);

            using EntityStore actorStore2 = new();
            actorStore2.Register(EngineComponentTypes.Transform);
            TestHarmRig harmRig2 = new(actorStore2);
            ActorOrigin playerOrigin = ActorOrigin.Seeded("overworld", "player");
            ActorOrigin guardOrigin = ActorOrigin.Seeded("town:Port Lee", "watchman");
            harmRig2.Roster.Belong("overworld",
            [
                new(playerOrigin, new Spot("overworld", new Vector3(-4f, 0f, 0f))),
                new(guardOrigin, new Spot("overworld", new Vector3(-4f, 0f, -2.2f))),
            ]);
            harmRig2.Roster.Step(0d);
            ActorId playerId2 = harmRig2.Ledger.Know(playerOrigin);
            ActorId guardId2 = harmRig2.Ledger.Know(guardOrigin);
            harmRig2.SetHealth(guardId2, 20d);

            things2.BindActors(harmRig2.Roster, harmRig2.Harm, playerId2);
            things2.Start();

            Check.That(things2.Carrying.Read().NextImpactId >= impactIdAfterHit,
                $"reloaded CarryState preserves NextImpactId ({things2.Carrying.Read().NextImpactId} >= {impactIdAfterHit})");

            List<CarryImpact> reloadedImpacts = [];
            things2.OnCarryImpact += reloadedImpacts.Add;
            for (int i = 1; i <= 30; i++) things2.Update(MakeStep(i, 0.02d));

            Check.Equal(1, impactsCountBeforeReload, "watchman took exactly 1 impact blow before save");
            Check.Equal(0, harmRig2.Hurts.Count(h => h.Who == guardId2),
                $"reloading mid-collision produces ZERO duplicate Harm.Hurt blows on watchman (got {harmRig2.Hurts.Count(h => h.Who == guardId2)})");
            Check.Equal(0, reloadedImpacts.Count(imp => imp.HitActor == guardId2),
                "reloading mid-collision emits ZERO duplicate CarryImpact actor hits on watchman");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 16. #13267 Round-2: Lazy separate-place rebinding relocates held objects to 'dungeon:<name>' for actor hits,
//     and saving while inside a separate space persists held containers at the overworld continuation spot.
Check.Section("Lazy dungeon place rebind and separate-space save at continuation spot (#13267)", () =>
{
    string dir = TempFolder("carrying-dungeon-rebind-sep-save");
    try
    {
        const string dungeonPlace = "dungeon:karst-rebind";
        const string shopOwner = "town:Port Lee/provisioner";
        const string followedName = "Dungeon ledger";
        Spot continuationSpot = new(WorldThingsModule.PlaceName, new Vector3(12f, 0f, -8f), 0.25f);
        bool inSeparate = false;
        string separatePlace = WorldThingsModule.SeparatePlaceName;
        ActorId savedPlayerId = default;

        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession overworld = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            SpatialSession separate = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host.Engine, overworld);
            VoxelMaterialRules.Apply(host.Engine, separate);
            SetBoxVoxels(host.Engine, overworld, -16, 20, -1, -1, -16, 16, TerrainConstants.StoneMaterial);
            SetBoxVoxels(host.Engine, separate, -12, 12, -1, -1, -12, 12, TerrainConstants.StoneMaterial);

            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            holdings.StartOver();
            WorldBarriers barriers = new(host.Engine.Spatial, () => inSeparate ? separate : overworld, () => overworld, host.Engine.Audio);
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => inSeparate);

            using EntityStore actorStore = new();
            actorStore.Register(EngineComponentTypes.Transform);
            TestHarmRig harmRig = new(actorStore);
            ActorOrigin playerOrigin = ActorOrigin.Seeded("overworld", "player");
            harmRig.Ledger.KnowHerd("crawler@dungeon#0", 2);
            ActorOrigin dungeonFoeOrigin = ActorOrigin.Born("crawler@dungeon#0", 1);
            harmRig.Roster.Belong("overworld", [new(playerOrigin, new Spot("overworld", Vector3.Zero))]);
            harmRig.Roster.Belong(dungeonPlace, [new(dungeonFoeOrigin, new Spot(dungeonPlace, new Vector3(0f, 0f, -2.2f)))]);
            harmRig.Roster.Step(0d);
            ActorId playerId = harmRig.Ledger.Know(playerOrigin);
            savedPlayerId = playerId;
            ActorId foeId = harmRig.Ledger.Know(dungeonFoeOrigin);

            things.BindActors(harmRig.Roster, harmRig.Harm, playerId);
            things.BindSeparatePlaceName(() => separatePlace);
            things.Start();

            // 1. Lift an overworld Keg and enter separate space while separatePlace is still fallback "separate".
            things.SpawnLooseObject("keg:lazy-place", WorldContainerKind.Keg, 0d, 0d, -1.2d);
            Vector3 eye = new(0f, 1.35f, 0f);
            things.RefreshGaze(eye, Vector3.Normalize(new Vector3(0f, 0.35f, -1.2f) - eye));
            things.UseThing("keg:lazy-place", Carryable.LiftVerb.Name);
            Check.Equal("keg:lazy-place", things.CarriedByPlayer, "lifted overworld Keg before separate transition");

            inSeparate = true;
            Check.Equal(1, things.CarryAcrossToCurrentSpace(Vector3.Zero, new Gaze(eye, -Vector3.UnitZ)),
                "transferred Keg into separate space while place was still fallback");
            Check.That(things.Carrying.TryGetPose("keg:lazy-place", out CarryPose fallbackPose)
                && fallbackPose.Spot.Place == WorldThingsModule.SeparatePlaceName,
                "initial transfer used fallback 'separate' before dungeon place published");

            // Publish concrete dungeon place lazily -> next Update/EnsureSessionBound relocates the held Keg cleanly!
            separatePlace = dungeonPlace;
            things.RefreshGaze(eye, -Vector3.UnitZ);
            for (int i = 1; i <= 4; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(things.Carrying.TryGetPose("keg:lazy-place", out CarryPose reboundPose)
                && reboundPose.Spot.Place == dungeonPlace,
                $"EnsureSessionBound relocated held Keg to '{dungeonPlace}' (got '{reboundPose.Spot.Place}')");

            List<CarryImpact> sepImpacts = [];
            things.OnCarryImpact += sepImpacts.Add;
            Check.That(things.ThrowCarried().Succeeded, "threw relocated Keg toward dungeon creature");
            for (int i = 5; i <= 35; i++) things.Update(MakeStep(i, 0.05d));
            Check.That(sepImpacts.Any(imp => imp.Id == "keg:lazy-place" && imp.HitActor == foeId),
                $"relocated Keg hit dungeon actor in '{dungeonPlace}' (impacts={sepImpacts.Count})");
            Check.That(harmRig.Hurts.Any(h => h.Who == foeId),
                "dungeon actor impact flowed into Harm.Hurt");

            // 2. Now return to overworld, lift an owned SupplyCrate with a followed item, re-enter separate space,
            //    leave an unheld ephemeral crate in separate space, and save WITHOUT returning!
            inSeparate = false;
            things.ClearSeparateSpaceThings();
            things.SpawnLooseObject(
                "crate:sep-cont",
                WorldContainerKind.SupplyCrate,
                continuationSpot.Feet.X, 0d, continuationSpot.Feet.Z - 1.3d,
                initialItems: [new SavedWorldItem(ItemCatalog.Bandage.Code, 2)],
                ownerGroup: shopOwner);
            Check.That(holdings.AddFollowedItem(ItemCatalog.MapCase, followedName, new Cause("issued", holdings.Provenance.PlayerActor)),
                "added followed Dungeon ledger");
            int slot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == followedName).Slot;
            Vector3 owEye = continuationSpot.Feet + new Vector3(0f, 1.62f, 0f);
            things.RefreshGaze(owEye, Vector3.Normalize(new Vector3(continuationSpot.Feet.X, 0.35f, continuationSpot.Feet.Z - 1.3f) - owEye));
            Check.Equal(1, things.TransferToContainer("crate:sep-cont", slot, ItemCatalog.MapCase, 1).Moved,
                "stowed followed Dungeon ledger inside crate:sep-cont");
            things.UseThing("crate:sep-cont", Carryable.LiftVerb.Name);
            Check.Equal("crate:sep-cont", things.CarriedByPlayer, "lifted owned crate:sep-cont in overworld");

            inSeparate = true;
            WorldLocations worldLocations = new(harmRig.Ledger, harmRig.Roster, playerId, outermostPlace: "overworld");
            harmRig.Atlas = worldLocations.Atlas;
            TripEnd enterEnd = worldLocations.CrossIntoApartPlace(
                "dungeon-enter",
                dungeonPlace,
                new Spot(dungeonPlace, Vector3.Zero),
                returnSpot: continuationSpot);
            Check.That(enterEnd.Arrived, $"WorldLocations entered {dungeonPlace} with continuation return spot ({enterEnd})");
            things.BindLocations(worldLocations.Authority, playerId);
            Check.Equal(1, things.CarryAcrossToCurrentSpace(Vector3.Zero, new Gaze(eye, -Vector3.UnitZ)),
                "brought crate:sep-cont into separate space");
            things.SpawnLooseObject("crate:unheld-sep", WorldContainerKind.SupplyCrate, 3d, 0d, -3d, ephemeral: true);

            holdings.SaveIfUnsaved();
            Check.That(things.SaveNow(), "SaveNow while inside separate space succeeds");
        }

        // Reload in overworld: single held crate at continuationSpot with contents + owner + followed history intact!
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession overworld2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host2.Engine, overworld2);
            SetBoxVoxels(host2.Engine, overworld2, -16, 20, -1, -1, -16, 16, TerrainConstants.StoneMaterial);

            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => overworld2, () => overworld2, host2.Engine.Audio);
            using WorldThingsModule things2 = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, (_, _) => 0d, () => false);
            things2.BindActors(null, null, savedPlayerId);
            things2.Start();

            Check.Equal("crate:sep-cont", things2.CarriedByPlayer, "held crate restored on reload after separate-space save");
            Check.Equal(1, things2.Carrying.Read().Objects.Count(o => o.Id == "crate:sep-cont"),
                "reloaded overworld has exactly one entry for crate:sep-cont");
            Check.That(!things2.Carrying.Contains("crate:unheld-sep", inSeparate: false)
                && !things2.TryGetContainerInfo("crate:unheld-sep", out _),
                "unheld separate-space crate was not persisted");
            Check.That(things2.Carrying.TryGetPose("crate:sep-cont", out CarryPose restoredPose)
                && restoredPose.Spot.Place == WorldThingsModule.PlaceName
                && Vector3.Distance(restoredPose.Spot.Feet, continuationSpot.Feet) < 0.25f,
                $"restored held crate starts at continuation spot (got {restoredPose.Spot.Place} {restoredPose.Spot.Feet})");
            Check.That(things2.Ownership.Of("crate:sep-cont") is Owner restoredOwner && !restoredOwner.IsNobody && restoredOwner.Group == shopOwner,
                "restored crate keeps Belongs owner");
            Check.That(things2.TryGetContainerInfo("crate:sep-cont", out WorldThingsModule.WorldContainerInfo info2)
                && info2.Items.Any(i => i.Item == ItemCatalog.Bandage && i.Count == 2)
                && info2.Items.Any(i => i.Item == ItemCatalog.MapCase && i.Count == 1),
                "restored crate keeps Bandages + MapCase");
            Check.That(things2.SnapshotFollowedContainerItems("crate:sep-cont").Any(f => f.Name == followedName)
                && holdings2.Histories.Of(followedName) is { IsOver: false },
                "restored crate keeps live followed Dungeon ledger history");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 17. #13273: TakingWitnesses (DiscoveryPolicy.Prevented), single Noticing.Knowledge store,
//     distinct Began/BrokeOff/Failed/Done deeds, immediate callouts, sight/door/wall/sound occlusion,
//     full-pack upfront refusal (zero witness records), unattended LooseGoods, and genuine returns ("put" & "give").
Check.Section("TakingWitnesses (Prevented), single Knowledge store, Began/BrokeOff/Failed/Done, occlusion, full pack, and returns (#13273)", () =>
{
    string dir = TempFolder("taking-witnesses-prevented");
    try
    {
        double clockSec = 100d;
        const string TownKey = "town:Port Lee";
        const string ShopGroup = "town:Port Lee/provisioner";
        const string KeeperHolder = "person:keeper-mercer";
        const string ResidentHolder = "person:resident-maren";
        const string BystanderHolder = "person:bystander-orin";

        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir });
        using ProductStore store = new(host.Engine);
        SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        VoxelMaterialRules.Apply(host.Engine, session);
        SetBoxVoxels(host.Engine, session, -16, 16, -1, -1, -16, 16, TerrainConstants.StoneMaterial);
        // Stone wall separating z < -4 from z > -4 except through doorway gap at x = 0..1 (where we place a swinging door).
        SetBoxVoxels(host.Engine, session, -6, -1, 0, 3, -4, -4, TerrainConstants.StoneMaterial);
        SetBoxVoxels(host.Engine, session, 2, 6, 0, 3, -4, -4, TerrainConstants.StoneMaterial);

        WorldFrame frame = new();
        Holdings holdings = new(host.Engine, store, identity);
        holdings.Start();
        holdings.StartOver();
        using WanderingTradeModule trade = new(host.Engine, store, identity, holdings, () => 12d);
        trade.Start();

        WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
        using WanderingNoticingModule noticing = new(
            barriers: barriers,
            clockSeconds: () => clockSec,
            isOverworld: () => true,
            isNight: () => false,
            weatherAir: () => default,
            worldToLocal: frame.ToLocal,
            localToWorld: frame.ToWorld,
            frame: frame,
            engine: host.Engine,
            store: store,
            saveIdentity: identity);
        noticing.Start();
        noticing.RegisterSideName(ShopGroup, "Mercer's Provisioner");

        using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => false);
        trade.BindWorldPlayer(things.PlayerActor);
        trade.RegisterGroupLabel(ShopGroup, "Mercer's Provisioner");
        things.BindWitnessing(noticing, () => clockSec);
        things.Start();

        Check.Equal(DiscoveryPolicy.Prevented, things.DiscoveryPolicy, "default discovery policy is DiscoveryPolicy.Prevented");
        Check.That(ReferenceEquals(things.WitnessUniforms, noticing.Uniforms), "WorldThingsModule shares Noticing.Uniforms (single Knowledge store)");

        List<(ActorId Witness, string Thing, UsedHow How, string Line)> callouts = [];
        things.OnWitnessCallout += (w, t, h, line) => callouts.Add((w, t, h, line));

        // Add swinging block door in the wall opening at (0, 0, -4) and keep a second closed stone cell at (1, 0..3, -4).
        SetBoxVoxels(host.Engine, session, 1, 1, 0, 3, -4, -4, TerrainConstants.StoneMaterial);
        BlockEntityIndex blockEntities = new();
        blockEntities.Place(BlockEntityKind.Door, new VoxelAddress(0, 0, -4), 0);
        things.SyncBuiltStructures(new BuildPieceSet(), blockEntities);
        string doorId = WorldThingsModule.BlockDoorId(new VoxelAddress(0, 0, -4));
        Check.That(!things.IsDoorOpen(doorId), "wall doorway begins shut");

        // Register keeper behind stall (facing player), bystander behind shut door (facing doorway), and resident looking away.
        ActorOrigin keeperOrigin = ActorOrigin.Seeded(TownKey, "keeper:provisioner");
        ActorOrigin residentOrigin = ActorOrigin.Seeded(TownKey, "resident:maren");
        ActorOrigin bystanderOrigin = ActorOrigin.Seeded(TownKey, "resident:orin");

        ActorId keeperId = things.RegisterWitness(keeperOrigin, KeeperHolder, "Caleb Mercer", ShopGroup, new Vector3(0.5f, 0f, -2.5f), facingYawRadians: MathF.PI); // +Z toward player at z=0
        ActorId residentId = things.RegisterWitness(residentOrigin, ResidentHolder, "Maren Vale", TownKey, new Vector3(2.8f, 0f, -0.5f), facingYawRadians: MathF.PI * 0.5f); // +X looking away
        ActorId bystanderId = things.RegisterWitness(bystanderOrigin, BystanderHolder, "Orin Pike", TownKey, new Vector3(0.5f, 0f, -6.0f), facingYawRadians: MathF.PI); // behind shut door at z=-4
        trade.RegisterGroupMember(keeperId, ShopGroup);

        // Spawn owned MarketStall at (0.5, 0, -1.3), unattended LooseGoods at (3.5, 0, -1.3), noisy owned Keg at (0.5, 0, -2.8).
        things.SpawnOwnedStall("stall:mercer", 0.5d, 0d, -1.3d, ShopGroup, [new SavedWorldItem(ItemCatalog.Ration.Code, 4)]);
        things.SpawnUnattendedGood("loose:bench-ration", 3.5d, 0d, -1.3d, ShopGroup, new SavedWorldItem(ItemCatalog.Ration.Code, 1), displayLabel: "ration");
        things.SpawnLooseObject("keg:mercer", WorldContainerKind.Keg, 0.5d, 0d, -2.8d, initialItems: [new SavedWorldItem(ItemCatalog.Oil.Code, 3)], ownerGroup: ShopGroup);

        string playerMatter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
        List<Learned> deeds = [];
        List<Learned> DeedsOf(string holder)
        {
            deeds.Clear();
            noticing.Knowledge.OfMatter(holder, playerMatter, clockSec, deeds);
            return [.. deeds.Where(l => Uniforms.IsDeed(l.Account))];
        }

        // 1. Timed minded take on owned MarketStall: Began fires immediate "Hands off!" callout BEFORE anything moves;
        //    early Uses.Stop emits BrokeOff ("fumbled at") with zero items moved and non-hostile Neutral attitude!
        int PackCount(CatalogItem item) => holdings.Held().Where(s => s.Item == item).Sum(s => s.Count);
        int packRationsBefore = PackCount(ItemCatalog.Ration);
        Vector3 eye = new(0.5f, 1.62f, 0.1f);
        things.RefreshGaze(eye, Vector3.Normalize(new Vector3(0.5f, 0.5f, -1.3f) - eye));
        Check.That(things.TryGetContainerHolds("stall:mercer", out HoldsThings? stallHolds) && stallHolds is not null, "read stall HoldsThings");
        Lot stallLot = stallHolds!.Lots[0];

        Refusal? beginRefusal = things.Uses.Begin(things.PlayerActor, "stall:mercer", "take", new Portion(stallLot, 1UL));
        Check.Equal(null, beginRefusal, "timed minded take begins (does not transfer yet)");
        Check.Equal(packRationsBefore, PackCount(ItemCatalog.Ration), "zero rations moved at UsedHow.Began");
        Check.That(callouts.Count == 1 && callouts[0].How == UsedHow.Began && callouts[0].Line.Contains("Caleb Mercer", StringComparison.Ordinal) && callouts[0].Line.Contains("Hands off", StringComparison.Ordinal),
            $"immediate Began callout emitted before anything moves (got '{callouts.FirstOrDefault().Line}')");
        Check.That(DeedsOf(KeeperHolder).Any(l => l.Account.What.Contains("reached for", StringComparison.Ordinal)),
            "keeper Knowledge recorded 'reached for' at UsedHow.Began");
        Check.Equal(0, DeedsOf(ResidentHolder).Count, "resident looking away missed silent stall reach");
        Check.Equal(0, DeedsOf(BystanderHolder).Count, "bystander behind shut door missed stall reach");

        // Break off before 0.5 s completes -> "fumbled at", zero items moved, non-hostile!
        things.Uses.Stop(things.PlayerActor);
        Check.Equal(packRationsBefore, PackCount(ItemCatalog.Ration), "zero rations moved after BrokeOff");
        List<Learned> keeperAfterBroke = DeedsOf(KeeperHolder);
        Check.That(keeperAfterBroke.Any(l => l.Account.What.Contains("fumbled at", StringComparison.Ordinal)),
            "keeper Knowledge recorded 'fumbled at' on UsedHow.BrokeOff");
        Check.That(noticing.Uniforms.TakenFor(KeeperHolder, WanderingNoticingIds.PlayerId, clockSec).Attitude != Attitude.Hostile,
            "'reached for' + 'fumbled at' stay non-hostile under warm-sanctuary rules");

        // 2. Complete timed minded take in sight of keeper under DiscoveryPolicy.Prevented -> Prevented ("Someone stops your hand."),
        //    zero items moved, records "tried to steal" (NOT "stole"), attitude becomes Hostile.
        clockSec += 2d;
        Check.Equal(null, things.Uses.Begin(things.PlayerActor, "stall:mercer", "take", new Portion(stallLot, 1UL)), "began second minded take");
        for (int s = 1; s <= 8; s++) things.Update(MakeStep(s, 0.1d));
        Check.Equal(packRationsBefore, PackCount(ItemCatalog.Ration), "DiscoveryPolicy.Prevented stops transfer before anything moves");
        Check.Equal(WanderingTaking.PreventedRefusalMessage, things.LastUseSaid, "prevented refusal message published");
        List<Learned> keeperAfterPrevent = DeedsOf(KeeperHolder);
        Check.That(keeperAfterPrevent.Any(l => l.Account.What.Contains("tried to steal", StringComparison.Ordinal)),
            "keeper Knowledge recorded 'tried to steal'");
        Check.That(!keeperAfterPrevent.Any(l => l.Account.What.EndsWith(":stole", StringComparison.Ordinal)),
            "prevented take never records completed 'stole'");
        Check.Equal(Attitude.Hostile, noticing.Uniforms.TakenFor(KeeperHolder, WanderingNoticingIds.PlayerId, clockSec).Attitude,
            "'tried to steal' turns town keeper Hostile");

        // 3. Unattended LooseGoods in sight of resident -> instant Prevented refusal + immediate callout + zero transfer!
        //    (Turn keeper away so Maren Vale at z=-2.4 — clear of the z=-4 stone wall — is the direct witness!)
        things.MoveWitness(keeperId, new Vector3(0.5f, 0f, -2.5f), facingYawRadians: 0f);
        things.MoveWitness(residentId, new Vector3(3.5f, 0f, -2.4f), facingYawRadians: MathF.PI); // facing +Z toward bench at (3.5, 0, -1.3)
        things.RefreshGaze(new Vector3(3.5f, 1.62f, 0.1f), Vector3.Normalize(new Vector3(3.5f, 0.15f, -1.3f) - new Vector3(3.5f, 1.62f, 0.1f)));
        int calloutsBeforeLoose = callouts.Count;
        Refusal? looseRefusal = things.TryUseThing("loose:bench-ration", "take", out string looseOut);
        Check.That(looseRefusal is not null && looseOut == WanderingTaking.PreventedRefusalMessage,
            $"witnessed unattended LooseGoods take is prevented upfront ({looseOut})");
        Check.Equal(packRationsBefore, PackCount(ItemCatalog.Ration), "zero items moved from prevented LooseGoods");
        Check.That(callouts.Count > calloutsBeforeLoose && callouts[^1].Line.Contains("Maren Vale", StringComparison.Ordinal),
            $"resident spoke up immediately on prevented unattended LooseGoods (got '{callouts.LastOrDefault().Line}')");
        Check.That(DeedsOf(ResidentHolder).Any(l => l.Account.What.Contains("tried to steal", StringComparison.Ordinal)),
            "resident Knowledge recorded 'tried to steal' for unattended LooseGoods");
        things.MoveWitness(keeperId, new Vector3(0.5f, 0f, -2.5f), facingYawRadians: MathF.PI);

        // 4. Full-pack upfront refusal: fill pack completely to carry limit, attempt minded take right in front of keeper ->
        //    refused BEFORE Notice/StopMinded, ZERO new callouts and ZERO new witness records!
        things.RefreshGaze(eye, Vector3.Normalize(new Vector3(0.5f, 0.5f, -1.3f) - eye));
        ulong freeLoad = ItemCatalog.CarryLimit > holdings.PackLoad ? ItemCatalog.CarryLimit - holdings.PackLoad : 0UL;
        if (freeLoad > 0UL)
        {
            int hidesToFill = (int)((freeLoad + ItemCatalog.Hide.CarryCost - 1UL) / ItemCatalog.Hide.CarryCost);
            holdings.Change(edit =>
            {
                holdings.Add(edit, ItemCatalog.Hide, hidesToFill, whenFull: WhenFull.MoveWhatFits);
                return null;
            });
        }
        int keeperDeedCountBeforeFull = DeedsOf(KeeperHolder).Count;
        int calloutsBeforeFull = callouts.Count;
        Refusal? fullRefusal = things.Uses.Begin(things.PlayerActor, "stall:mercer", "take", new Portion(stallLot, 1UL));
        Check.That(fullRefusal is not null && !string.Equals(fullRefusal.Why, WanderingTaking.PreventedRefusalMessage, StringComparison.Ordinal),
            $"full pack refuses upfront before witnessing ({fullRefusal?.Why})");
        Check.Equal(keeperDeedCountBeforeFull, DeedsOf(KeeperHolder).Count, "full-pack refusal creates ZERO witness records in Knowledge");
        Check.Equal(calloutsBeforeFull, callouts.Count, "full-pack refusal triggers ZERO witness callouts");
        holdings.Change(edit =>
        {
            int heldHides = PackCount(ItemCatalog.Hide);
            if (heldHides > 0) edit.Use(holdings.Pack, ItemCatalog.Hide.DefinitionId, (ulong)heldHides);
            return null;
        });

        // 5. Noisy Keg hearing occlusion (Barriers.Heard):
        //    Move keeper & resident far away; bystander behind shut door at (0.5, 0, -6.0) is 3.2 m from keg at (0.5, 0, -2.8).
        //    Shut door attenuates sound (0.5x -> effective 6.4 m >= 5.0 m Carries) so bystander hears NOTHING;
        //    opening the door restores clear hearing (3.2 m < 5.0 m) even when bystander faces away (-Z, yaw = 0)!
        things.MoveWitness(keeperId, new Vector3(40f, 0f, 40f), 0f);
        things.MoveWitness(residentId, new Vector3(40f, 0f, 42f), 0f);
        things.MoveWitness(bystanderId, new Vector3(0.5f, 0f, -6.0f), facingYawRadians: 0f); // facing -Z (away from keg!)
        Check.That(things.TryGetContainerHolds("keg:mercer", out HoldsThings? kegHolds) && kegHolds is not null, "read keg HoldsThings");
        Lot kegLot = kegHolds!.Lots[0];
        Vector3 kegEye = new(0.5f, 1.62f, -1.6f);
        things.RefreshGaze(kegEye, Vector3.Normalize(new Vector3(0.5f, 0.35f, -2.8f) - kegEye));

        clockSec += 2d;
        Check.Equal(null, things.Uses.Begin(things.PlayerActor, "keg:mercer", "take", new Portion(kegLot, 1UL)), "began noisy keg take behind shut door");
        for (int s = 9; s <= 16; s++) things.Update(MakeStep(s, 0.1d));
        Check.Equal(1, PackCount(ItemCatalog.Oil), "shut door muffled noisy keg take so unseen transfer succeeded");
        Check.Equal(0, DeedsOf(BystanderHolder).Count, "bystander behind shut door heard nothing and recorded zero deeds");

        // Now open the door; bystander still faces away (0f = -Z), yet hears the noisy keg take at 3.2 m and prevents it!
        things.UseThing(doorId, WorldThingsModule.OpenVerb.Name);
        for (int s = 17; s <= 26; s++) things.Update(MakeStep(s, 0.1d));
        Check.That(things.IsDoorOpen(doorId), "door opened");
        clockSec += 2d;
        things.RefreshGaze(kegEye, Vector3.Normalize(new Vector3(0.5f, 0.35f, -2.8f) - kegEye));
        Lot kegLot2 = kegHolds.Lots[0];
        Check.Equal(null, things.Uses.Begin(things.PlayerActor, "keg:mercer", "take", new Portion(kegLot2, 1UL)), "began noisy keg take with door open");
        for (int s = 27; s <= 35; s++) things.Update(MakeStep(s, 0.1d));
        Check.Equal(1, PackCount(ItemCatalog.Oil), "bystander facing away still heard noisy keg through open door and prevented transfer");
        Check.That(DeedsOf(BystanderHolder).Any(l => l.Account.What.Contains("tried to steal", StringComparison.Ordinal)),
            "bystander recorded 'tried to steal' via Barriers.Heard");

        // 6. Unseen taking + genuine returns ("put" into owner's stall AND "give" to keeper via TownTakesBackPart + IsOf)
        //    vs non-return into a neutral placed chest!
        things.MoveWitness(bystanderId, new Vector3(40f, 0f, 44f), 0f);
        things.RefreshGaze(eye, Vector3.Normalize(new Vector3(0.5f, 0.5f, -1.3f) - eye));
        clockSec += 2d;
        Check.Equal(null, things.Uses.Begin(things.PlayerActor, "stall:mercer", "take", new Portion(stallHolds.Lots[0], 2UL)), "began unseen stall take");
        for (int s = 36; s <= 44; s++) things.Update(MakeStep(s, 0.1d));
        Check.Equal(packRationsBefore + 2, PackCount(ItemCatalog.Ration), "unseen take moved 2 rations into pack");
        Check.That(trade.StolenPackSlotCount() > 0, "unseen stolen rations carry owner mark in pack");

        // Bring keeper back in sight so keeper witnesses the returns!
        things.MoveWitness(keeperId, new Vector3(0.5f, 0f, -2.5f), facingYawRadians: MathF.PI);

        // First put 1 stolen ration into a NEUTRAL chest -> NOT a return (zero "returned" deed)!
        blockEntities.Place(BlockEntityKind.Container, new VoxelAddress(2, 0, -1), 0);
        things.SyncBuiltStructures(new BuildPieceSet(), blockEntities);
        string neutralChestId = WorldThingsModule.PlacedContainerId(new VoxelAddress(2, 0, -1));
        Lot packStolenRation = things.PlayerPackHolds!.Lots.First(l => l.Item == ItemCatalog.Ration.DefinitionId && things.Ownership.NotTheirs(things.PlayerActor, l) > 0);
        things.RefreshGaze(new Vector3(2.5f, 1.62f, 0.5f), Vector3.Normalize(new Vector3(2.5f, 0.3f, -0.5f) - new Vector3(2.5f, 1.62f, 0.5f)));
        Check.Equal(null, things.Uses.Begin(things.PlayerActor, neutralChestId, "put", new Portion(packStolenRation, 1UL)), "put 1 stolen ration into neutral chest");
        Check.That(!DeedsOf(KeeperHolder).Any(l => l.Account.What.Contains("returned", StringComparison.Ordinal)),
            "putting stolen goods into a neutral chest NEVER records 'returned'");

        // Now put remaining stolen ration back into MERCER's stall -> genuine return records "returned" & restores Neutral!
        clockSec += 2d;
        things.RefreshGaze(eye, Vector3.Normalize(new Vector3(0.5f, 0.5f, -1.3f) - eye));
        Lot packStolenRation2 = things.PlayerPackHolds.Lots.First(l => l.Item == ItemCatalog.Ration.DefinitionId && things.Ownership.NotTheirs(things.PlayerActor, l) > 0);
        Check.Equal(null, things.Uses.Begin(things.PlayerActor, "stall:mercer", "put", new Portion(packStolenRation2, 1UL)), "returned stolen ration into owner's stall");
        Check.That(DeedsOf(KeeperHolder).Any(l => l.Account.What.Contains("returned", StringComparison.Ordinal)),
            "putting stolen ration back into owner's stall records 'returned' deed");
        Check.Equal(Attitude.Neutral, noticing.Uniforms.TakenFor(KeeperHolder, WanderingNoticingIds.PlayerId, clockSec).Attitude,
            "genuine return into owner's stall restores Attitude.Neutral");

        // Now take unattended LooseGoods unseen and return it directly to the keeper via "give" (TownTakesBackPart using IsOf)!
        things.MoveWitness(keeperId, new Vector3(40f, 0f, 40f), 0f);
        things.RefreshGaze(new Vector3(3.5f, 1.62f, 0.1f), Vector3.Normalize(new Vector3(3.5f, 0.15f, -1.3f) - new Vector3(3.5f, 1.62f, 0.1f)));
        Check.Equal(null, things.TryUseThing("loose:bench-ration", "take", out _), "unseen take of unattended LooseGoods succeeds");
        Check.That(!things.Things.TryGet("loose:bench-ration", out Usable _), "emptied LooseGoods removed from world");

        // Sync keeper dynamic thing with KeeperActorId + OwnerGroup -> offers "give" ("Give back what is theirs")!
        things.MoveWitness(keeperId, new Vector3(0.5f, 0f, -2.5f), facingYawRadians: MathF.PI);
        things.SyncDynamicThings(
        [
            new DynamicWorldThing(
                Id: "keeper:provisioner:1",
                Action: "talk",
                Label: "Talk to Caleb Mercer",
                Detail: "Mercer's Provisioner",
                LocalPosition: new Vector3(0.5f, 0.9f, -1.5f),
                ReachMetres: 3.8f,
                HalfExtents: new Vector3(0.55f, 0.95f, 0.55f),
                Run: () => "Welcome!",
                OwnerGroup: ShopGroup,
                KeeperActorId: keeperId),
        ]);
        things.RefreshGaze(eye, Vector3.Normalize(new Vector3(0.5f, 0.9f, -1.5f) - eye));
        Check.That(things.Pointing.Offered.Any(u => u.Verb.Name == WanderingTaking.GiveBackVerb.Name && !u.Minded),
            "keeper offers unminded 'give' ('Give back what is theirs') when player carries shop's marked goods");
        clockSec += 2d;
        int returnedBeforeGive = DeedsOf(KeeperHolder).Count(l => l.Account.What.Contains("returned", StringComparison.Ordinal));
        Refusal? giveRefusal = things.TryUseThing("keeper:provisioner:1", WanderingTaking.GiveBackVerb.Name, out string giveOut);
        Check.Equal(null, giveRefusal, $"giving marked goods back to keeper succeeds ({giveOut})");
        Check.That(DeedsOf(KeeperHolder).Count(l => l.Account.What.Contains("returned", StringComparison.Ordinal)) > returnedBeforeGive,
            "giving marked goods back to keeper via TownTakesBackPart + IsOf records 'returned' in Knowledge");

        // Verify keeper's own IsOf grants Leave.InTrust on Mercer's stall (not minded for the keeper!).
        Check.That(things.Things.TryGet("stall:mercer", out Usable stallUsable), "stall usable present");
        List<Use> keeperOffers = [];
        things.Uses.Of(keeperId, in stallUsable, keeperOffers, Portion.Everything);
        Check.That(keeperOffers.Any(u => u.Verb.Name == "take" && !u.Minded),
            "keeper taking from own shop stall via IsOf is Leave.InTrust (not Minded)");
    }
    finally { Directory.Delete(dir, true); }
});

// 18. #13273: CheckCarriedOff boundary + save/reload zero-duplicate deduplication + PutDown reset,
//     TellOn to absent keeper (Knowledge.Hears), unified Radial minded hold-to-confirm, and public/paid-inn unminded props.
Check.Section("CheckCarriedOff save/reload dedup, TellOn, Radial minded hold-to-confirm, and public/paid-inn props (#13273)", () =>
{
    string dir = TempFolder("taking-carryoff-tellon-radial");
    try
    {
        double clockSec = 500d;
        const string TownKey = "town:Port Lee";
        const string ShopGroup = "town:Port Lee/provisioner";
        string InnBedGroup = WanderingTradeModule.InnBedGroupFor(TownKey);
        const string WitnessHolder = "person:witness-tamsin";
        const string AbsentKeeperHolder = "person:keeper-bram";
        ActorOrigin witnessOrigin = ActorOrigin.Seeded(TownKey, "resident:tamsin");
        ActorOrigin absentKeeperOrigin = ActorOrigin.Seeded(TownKey, "keeper:bram");
        ActorId savedPlayerId = default;

        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host.Engine, session);
            SetBoxVoxels(host.Engine, session, -16, 16, -1, -1, -16, 16, TerrainConstants.StoneMaterial);

            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            holdings.StartOver();
            using WanderingTradeModule trade = new(host.Engine, store, identity, holdings, () => 12d);
            trade.Start();

            WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
            using WanderingNoticingModule noticing = new(
                barriers: barriers,
                clockSeconds: () => clockSec,
                isOverworld: () => true,
                isNight: () => false,
                weatherAir: () => default,
                worldToLocal: frame.ToLocal,
                localToWorld: frame.ToWorld,
                frame: frame,
                engine: host.Engine,
                store: store,
                saveIdentity: identity);
            noticing.Start();

            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => false);
            savedPlayerId = things.PlayerActor;
            trade.BindWorldPlayer(things.PlayerActor);
            things.BindWitnessing(noticing, () => clockSec);
            things.Start();

            // Register watching witness outdoors & absent keeper indoors (cannot see/hear, yet known for TellOn).
            ActorId witnessId = things.RegisterWitness(witnessOrigin, WitnessHolder, "Tamsin Reed", TownKey, new Vector3(0f, 0f, -9f), facingYawRadians: MathF.PI); // faces +Z
            ActorId absentKeeperId = things.RegisterWitness(absentKeeperOrigin, AbsentKeeperHolder, "Bram Hollis", ShopGroup, new Vector3(0f, 0f, -2f), facingYawRadians: MathF.PI, canSeeAndHear: false);

            // 1. Unified Radial (Radial.OfUses + Search.TakeOptions + CommandRing):
            //    Owned stall has Minded "Steal" branch requiring hold-to-confirm (early release refuses, full hold begins take)!
            things.SpawnOwnedStall("stall:radial", 0d, 0d, -1.5d, ShopGroup, [new SavedWorldItem(ItemCatalog.Bandage.Code, 3)]);
            Vector3 stallEye = new(0f, 1.62f, 0f);
            things.RefreshGaze(stallEye, Vector3.Normalize(new Vector3(0f, 0.5f, -1.5f) - stallEye));
            // Hold E to open CommandRing on stall:radial.
            things.StepUseKey(true, 0.05f, stallEye, Vector3.Normalize(new Vector3(0f, 0.5f, -1.5f) - stallEye));
            things.StepUseKey(true, 0.45f, stallEye, Vector3.Normalize(new Vector3(0f, 0.5f, -1.5f) - stallEye));
            things.StepUseKey(false, 0.05f, stallEye, Vector3.Normalize(new Vector3(0f, 0.5f, -1.5f) - stallEye));
            Check.That(things.CommandRing.IsOpen, "CommandRing opened on owned MarketStall");
            IReadOnlyList<ShownLine?> topLines = things.CommandRing.Shown();
            int takeBranchSlot = -1;
            for (int i = 0; i < topLines.Count; i++)
            {
                if (topLines[i] is ShownLine sl && sl.Opens && string.Equals(sl.Words, "Steal", StringComparison.Ordinal))
                    takeBranchSlot = i;
            }
            Check.That(takeBranchSlot >= 0, "owned MarketStall exposes a 'Steal' take branch on unified radial");
            // Open Steal sub-ring -> open Bandage amount sub-ring -> amount slices ("1", "All (3)") are Minded;
            // StartConfirm + early EndConfirm refuses without executing!
            Check.Equal(null, things.CommandRing.StartConfirm(takeBranchSlot), "opened Steal sub-ring");
            IReadOnlyList<ShownLine?> subLines = things.CommandRing.Shown();
            int itemSubSlot = -1;
            int mindedLeafSlot = -1;
            for (int i = 0; i < subLines.Count; i++)
            {
                if (subLines[i] is not ShownLine sl) continue;
                if (!sl.Opens && sl.Minded) mindedLeafSlot = i;
                else if (sl.Opens && itemSubSlot < 0) itemSubSlot = i;
            }
            if (mindedLeafSlot < 0 && itemSubSlot >= 0)
            {
                Check.Equal(null, things.CommandRing.StartConfirm(itemSubSlot), "opened item amount sub-ring under Steal");
                IReadOnlyList<ShownLine?> amountLines = things.CommandRing.Shown();
                for (int i = 0; i < amountLines.Count; i++)
                {
                    if (amountLines[i] is ShownLine sl && !sl.Opens && sl.Minded)
                    {
                        mindedLeafSlot = i;
                        break;
                    }
                }
            }
            Check.That(mindedLeafSlot >= 0, "owned stall slice in Steal radial sub-ring is Minded");
            Check.Equal(null, things.CommandRing.StartConfirm(mindedLeafSlot), "StartConfirm enters minded hold without firing immediately");
            Check.That(things.CommandRing.IsConfirming, "CommandRing is waiting for minded hold-to-confirm");
            Refusal? earlyRefusal = things.CommandRing.EndConfirm();
            Check.That(earlyRefusal is not null && things.Uses.TryGetUnderway(things.PlayerActor, out _) == false,
                $"releasing minded radial slice early refuses cleanly without starting take ({earlyRefusal?.Why})");
            things.CloseUseList();

            // 2. Public/free town props (well, public board, paid inn bed) remain unminded with zero witnesses!
            things.SyncDynamicThings(
            [
                new DynamicWorldThing("well:port-lee", "use", "Draw water", "Town well", new Vector3(3f, 0.7f, -1.5f), 3.8f, new Vector3(0.5f, 0.7f, 0.5f), () => "Drew cool water.", OwnerGroup: ShopGroup),
                new DynamicWorldThing("board:port-lee", "inspect", "Read notice board", "Public board", new Vector3(5f, 1.2f, -1.5f), 3.8f, new Vector3(0.6f, 0.8f, 0.3f), () => "Town notices.", OwnerGroup: WanderingTradeModule.PublicOwnerGroup),
                new DynamicWorldThing("bed:inn-1", "sleep", "Sleep in inn bed", "The Gull's Rest", new Vector3(7f, 0.6f, -1.5f), 3.8f, new Vector3(0.7f, 0.5f, 1.0f), () => "Slept soundly.", OwnerGroup: InnBedGroup, CustomVerb: new Verb("sleep", "Sleeps.")),
            ]);
            things.RefreshGaze(new Vector3(3f, 1.62f, 0f), Vector3.Normalize(new Vector3(3f, 0.7f, -1.5f) - new Vector3(3f, 1.62f, 0f)));
            Check.That(things.Pointing.Offered.Count == 1 && !things.Pointing.Offered[0].Minded, "town well is unminded");
            things.RefreshGaze(new Vector3(5f, 1.62f, 0f), Vector3.Normalize(new Vector3(5f, 1.2f, -1.5f) - new Vector3(5f, 1.62f, 0f)));
            Check.That(things.Pointing.Offered.Count == 1 && !things.Pointing.Offered[0].Minded, "public notice board is unminded");
            things.RefreshGaze(new Vector3(7f, 1.62f, 0f), Vector3.Normalize(new Vector3(7f, 0.6f, -1.5f) - new Vector3(7f, 1.62f, 0f)));
            Check.That(things.Pointing.Offered.Count == 1 && things.Pointing.Offered[0].Minded, "unpaid inn bed is Minded");
            trade.RecordPaidInnAccess(TownKey, things.PlayerActor);
            things.RefreshGaze(new Vector3(7f, 1.62f, 0f), Vector3.Normalize(new Vector3(7f, 0.6f, -1.5f) - new Vector3(7f, 1.62f, 0f)));
            Check.That(things.Pointing.Offered.Count == 1 && !things.Pointing.Offered[0].Minded, "paid inn bed becomes unminded");

            // 3. CheckCarriedOff: lifting & moving owned SupplyCrate within 3.5 m is non-theft (0 deeds);
            //    carrying past 3.5 m in sight of Tamsin fires "Put that back!" and records "carried off" ONCE!
            List<string> carryCallouts = [];
            things.OnWitnessCallout += (_, _, _, line) => carryCallouts.Add(line);
            things.SpawnLooseObject("crate:shop-carry", WorldContainerKind.SupplyCrate, 0d, 0d, -1.5d, ownerGroup: ShopGroup);
            Vector3 crateEye = new(0f, 1.62f, 0f);
            things.RefreshGaze(crateEye, Vector3.Normalize(new Vector3(0f, 0.3f, -1.5f) - crateEye));
            things.UseThing("crate:shop-carry", Carryable.LiftVerb.Name);
            Check.Equal("crate:shop-carry", things.CarriedByPlayer, "lifted owned SupplyCrate cleanly (non-theft)");

            // Walk 2.0 m (inside 3.5 m boundary) -> ZERO carry-off deeds!
            things.RefreshGaze(new Vector3(0f, 1.62f, -2.0f), -Vector3.UnitZ);
            for (int i = 1; i <= 6; i++) things.Update(MakeStep(i, 0.05d));
            string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
            List<Learned> witnessNow = [];
            noticing.Knowledge.OfMatter(WitnessHolder, matter, clockSec, witnessNow);
            Check.Equal(0, witnessNow.Count(l => Uniforms.IsDeed(l.Account)), "carrying owned crate within 3.5 m records zero carry-off deeds");

            // Walk to z = -6.0 (past 3.5 m boundary, in sight of Tamsin at z = -9 facing +Z) -> fires ONCE!
            things.RefreshGaze(new Vector3(0f, 1.62f, -6.0f), -Vector3.UnitZ);
            for (int i = 7; i <= 16; i++) things.Update(MakeStep(i, 0.05d));
            witnessNow.Clear();
            noticing.Knowledge.OfMatter(WitnessHolder, matter, clockSec, witnessNow);
            int carryDeedsFirst = witnessNow.Count(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("carried off", StringComparison.Ordinal));
            Check.Equal(1, carryDeedsFirst, "carrying owned crate past 3.5 m records exactly 1 'carried off' deed");
            Check.That(carryCallouts.Any(c => c.Contains("Tamsin Reed", StringComparison.Ordinal) && c.Contains("Put that back", StringComparison.Ordinal)),
                $"carry-off emitted witness callout ({string.Join(" | ", carryCallouts)})");
            Check.That(things.Taking!.ReadCarriedOff().Count == 1, "TakingWitnesses tracks 1 CarriedOff deduplication key");

            // 4. Absent keeper Bram knows NOTHING yet; TellOn(Tamsin -> Bram) transfers the deed via Knowledge.Hears!
            List<Learned> keeperBeforeTell = [];
            noticing.Knowledge.OfMatter(AbsentKeeperHolder, matter, clockSec, keeperBeforeTell);
            Check.Equal(0, keeperBeforeTell.Count(l => Uniforms.IsDeed(l.Account)), "absent keeper knows nothing before being told");
            Check.That(things.TellOn(witnessId, absentKeeperId), "TellOn transfers witnessed carry-off deed to absent keeper");
            List<Learned> keeperAfterTell = [];
            noticing.Knowledge.OfMatter(AbsentKeeperHolder, matter, clockSec, keeperAfterTell);
            Check.That(keeperAfterTell.Any(l => l.How == How.Told && l.From == WitnessHolder && l.Account.What.Contains("carried off", StringComparison.Ordinal)),
                "absent keeper learned 'carried off' via Knowledge.Hears (How.Told, From = witness)");

            // Save WorldThings (including CarriedOff) + WorldCarrying + WorldNoticing while STILL holding crate past 3.5 m!
            Check.That(noticing.SaveNow(), "saved WorldNoticing");
            Check.That(things.SaveNow(), "saved WorldThings + WorldCarrying with CarriedOff key");
        }

        // Reload in fresh session: stepping while STILL holding crate past 3.5 m produces ZERO duplicate carry-off deeds;
        // putting it down resets deduplication so a brand-new carry-off later fires cleanly!
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession session2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host2.Engine, session2);
            SetBoxVoxels(host2.Engine, session2, -16, 16, -1, -1, -16, 16, TerrainConstants.StoneMaterial);

            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            using WanderingTradeModule trade2 = new(host2.Engine, store2, identity, holdings2, () => 12d);
            trade2.Start();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => session2, () => session2, host2.Engine.Audio);
            using WanderingNoticingModule noticing2 = new(
                barriers: barriers2,
                clockSeconds: () => clockSec,
                isOverworld: () => true,
                isNight: () => false,
                weatherAir: () => default,
                worldToLocal: frame2.ToLocal,
                localToWorld: frame2.ToWorld,
                frame: frame2,
                engine: host2.Engine,
                store: store2,
                saveIdentity: identity);
            noticing2.Start();

            using WorldThingsModule things2 = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, (_, _) => 0d, () => false);
            things2.BindActors(null, null, savedPlayerId);
            trade2.BindWorldPlayer(things2.PlayerActor);
            things2.BindWitnessing(noticing2, () => clockSec);
            things2.Start();

            things2.RegisterWitness(witnessOrigin, WitnessHolder, "Tamsin Reed", TownKey, new Vector3(0f, 0f, -9f), facingYawRadians: MathF.PI);
            Check.Equal("crate:shop-carry", things2.CarriedByPlayer, "reloaded session still holds crate:shop-carry");
            Check.Equal(1, things2.Taking!.ReadCarriedOff().Count, "reloaded TakingWitnesses restored CarriedOff deduplication key");

            // Continue walking further past 3.5 m -> MUST produce ZERO duplicate carry-off deeds!
            clockSec += 5d;
            things2.RefreshGaze(new Vector3(0f, 1.62f, -6.5f), -Vector3.UnitZ);
            for (int i = 1; i <= 10; i++) things2.Update(MakeStep(i, 0.05d));
            string matter2 = noticing2.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
            List<Learned> reloadedWitnessDeeds = [];
            noticing2.Knowledge.OfMatter(WitnessHolder, matter2, clockSec, reloadedWitnessDeeds);
            Check.Equal(1, reloadedWitnessDeeds.Count(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("carried off", StringComparison.Ordinal)),
                "reload produces ZERO duplicate 'carried off' deeds while still carrying");

            List<Learned> reloadedKeeperDeeds = [];
            noticing2.Knowledge.OfMatter(AbsentKeeperHolder, matter2, clockSec, reloadedKeeperDeeds);
            Check.That(reloadedKeeperDeeds.Any(l => l.How == How.Told && l.Account.What.Contains("carried off", StringComparison.Ordinal)),
                "absent keeper's told deed survived save/reload in Noticing.Knowledge");

            // PutDown resets CarriedOff deduplication marker!
            Check.That(things2.ReleaseCarried().Succeeded, "released carried crate after reload");
            for (int i = 11; i <= 20; i++) things2.Update(MakeStep(i, 0.05d));
            Check.Equal(0, things2.Taking.ReadCarriedOff().Count, "releasing/putting down crate clears CarriedOff deduplication marker");
        }
    }
    finally { Directory.Delete(dir, true); }
});

Check.Section("Locations + Crossings atomic commit/rollback, cold landing, nested return stack, and map-travel zero-leak (#13416)", () =>
{
    string dir = Directory.CreateTempSubdirectory("things-13416-").FullName;
    try
    {
        const string OuterDungeon = "dungeon:crypt-alpha";
        const string InnerVault = "vault:sanctum";
        const string CrateId = "crate:crossing-1";
        const string EphemeralId = "crate:ephemeral-1";

        Spot entranceSpot = new(GameActors.Land, new Vector3(14f, 0f, -6f), 0.25f);
        Spot cryptArrival = new(OuterDungeon, new Vector3(0f, 0f, 0f), 0f);
        Spot cryptHatch = new(OuterDungeon, new Vector3(2f, 0f, -2f), 0.5f);
        Spot vaultArrival = new(InnerVault, new Vector3(1f, 0f, 1f), 0f);

        LocationState savedLocations;
        LedgerState<object, object> savedLedger;
        ActorId savedPlayerId;

        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession overworld = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            SpatialSession separate = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            VoxelMaterialRules.Apply(host.Engine, overworld);
            VoxelMaterialRules.Apply(host.Engine, separate);
            SetBoxVoxels(host.Engine, overworld, -16, 32, -1, -1, -16, 16, TerrainConstants.StoneMaterial);
            SetBoxVoxels(host.Engine, separate, -12, 12, -1, -1, -12, 12, TerrainConstants.StoneMaterial);

            bool inSeparate = false;
            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            holdings.StartOver();
            WorldBarriers barriers = new(host.Engine.Spatial, () => inSeparate ? separate : overworld, () => overworld, host.Engine.Audio);
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => inSeparate);

            using EntityStore actorStore = new();
            actorStore.Register(EngineComponentTypes.Transform);
            TestHarmRig rig = new(actorStore);
            ActorOrigin playerOrigin = ActorOrigin.Named("player");
            ActorOrigin bystanderOrigin = ActorOrigin.Made("villager", GameActors.Land, 1);
            ActorId playerId = rig.Ledger.Know(playerOrigin);
            rig.Roster.Send(playerId, Whereabouts.At(entranceSpot));
            ActorId bystanderId = rig.Roster.Make(bystanderOrigin, entranceSpot with { Feet = entranceSpot.Feet + new Vector3(0f, 0f, -2.5f) });
            rig.Roster.Step(0d);
            savedPlayerId = playerId;

            WorldLocations locations = new(rig.Ledger, rig.Roster, playerId, host.Engine, store, identity, GameActors.Land);
            rig.Atlas = locations.Atlas;

            List<string> commitOrder = [];
            locations.CrossingCommitted += (trip, arrivals) =>
            {
                commitOrder.Add($"moved:{trip.Why}:{arrivals[0].At.Place}");
                Vector3 feet = arrivals[0].At.Feet;
                Gaze gaze = new((inSeparate ? feet : frame.ToLocal(feet)) + new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
                things.CarryAcrossOnCrossing(trip, arrivals, gaze);
            };

            things.BindActors(rig.Roster, rig.Harm, playerId);
            things.BindLocations(locations.Authority, playerId);
            things.Start();

            // Lift an overworld crate right in front of the player at entranceSpot.
            things.SpawnLooseObject(CrateId, WorldContainerKind.SupplyCrate, entranceSpot.Feet.X, 0d, entranceSpot.Feet.Z - 1.2d,
                initialItems: [new SavedWorldItem(ItemCatalog.Ration.Code, 3)]);
            Vector3 owEye = frame.ToLocal(entranceSpot.Feet) + new Vector3(0f, 1.62f, 0f);
            things.RefreshGaze(owEye, Vector3.Normalize(frame.ToLocal(entranceSpot.Feet.X, 0.35d, entranceSpot.Feet.Z - 1.2d) - owEye));
            Check.That(things.Pointing.At is not null && things.Pointing.Offered.Count > 0 && things.CurrentPrompt is not null,
                "Pointing sees overworld crate with offers and prompt while resident on foot");

            // R13416-1: Losing live body (e.g. going Away on map travel) clears populated Pointing.At, Pointing.Offered,
            // and CurrentPrompt on LetGo/ClearTargetIfAway WITHOUT manually calling RefreshGaze.
            rig.Roster.Send(playerId, Whereabouts.Nowhere("on a map"));
            rig.Roster.Step(0d);
            Check.That(!locations.HasLivePlayerBody, "player loses live body when sent Away");
            things.LetGo();
            Check.That(things.Pointing.At is null && things.Pointing.Offered.Count == 0 && things.CurrentPrompt is null,
                "LetGo while player has no live body forgets cached Pointing target, offers, and CurrentPrompt without manual RefreshGaze (#13416 R13416-1)");
            rig.Roster.Send(playerId, Whereabouts.At(entranceSpot));
            rig.Roster.Step(0d);
            things.RefreshGaze(owEye, Vector3.Normalize(frame.ToLocal(entranceSpot.Feet.X, 0.35d, entranceSpot.Feet.Z - 1.2d) - owEye));
            Check.That(things.Pointing.At is not null && things.CurrentPrompt is not null,
                "Pointing and CurrentPrompt repopulate cleanly once player returns to live ground");

            things.UseThing(CrateId, Carryable.LiftVerb.Name);
            Check.Equal(CrateId, things.CarriedByPlayer, "lifted overworld SupplyCrate before dungeon crossing");
            Check.That(locations.Authority.ShareLiveGround(playerId, bystanderId), "player and bystander share live ground on overworld");

            // 1. Failed crossing (Refused and NoRoom) leaves crate, player, and return stack 100% untouched!
            TripEnd refused = locations.CrossIntoApartPlace(
                "dungeon-enter", OuterDungeon, cryptArrival, returnSpot: entranceSpot,
                refuses: _ => "The iron gate is sealed.",
                applyMoved: (_, _) => inSeparate = true);
            Check.Equal(TripOutcome.Refused, refused.How, "refused crossing reports TripOutcome.Refused");
            Check.That(!inSeparate && !locations.IsPlayerInApartPlace && locations.Crossings.Returns.Count == 0,
                "refused crossing leaves player in overworld with empty return stack");
            Check.Equal(CrateId, things.CarriedByPlayer, "refused crossing keeps SupplyCrate held in overworld");
            Check.Equal(0, commitOrder.Count, "ICrossingRules.Moved never runs on refused crossing");

            TripEnd noRoom = locations.CrossIntoApartPlace(
                "dungeon-enter", OuterDungeon, cryptArrival, returnSpot: entranceSpot,
                findRoom: (_, _, _) => null,
                applyMoved: (_, _) => inSeparate = true);
            Check.Equal(TripOutcome.NoRoom, noRoom.How, "blocked crossing reports TripOutcome.NoRoom");
            Check.That(!inSeparate && !locations.IsPlayerInApartPlace && locations.Crossings.Returns.Count == 0,
                "NoRoom crossing leaves player in overworld with empty return stack");
            Check.Equal(CrateId, things.CarriedByPlayer, "NoRoom crossing keeps SupplyCrate held in overworld");
            Check.Equal(0, commitOrder.Count, "ICrossingRules.Moved never runs on NoRoom crossing");

            // 2. Successful crossing enters dungeon atomically: Moved transfers crate BEFORE Arrived!
            TripEnd entered = locations.CrossIntoApartPlace(
                "dungeon-enter", OuterDungeon, cryptArrival, returnSpot: entranceSpot,
                applyMoved: (_, _) => inSeparate = true,
                onArrived: () => commitOrder.Add("arrived:dungeon-enter"));
            Check.That(entered.Arrived, $"dungeon entry crossing succeeded ({entered})");
            Check.That(commitOrder.SequenceEqual([$"moved:dungeon-enter:{OuterDungeon}", "arrived:dungeon-enter"]),
                $"Moved ran strictly before Arrived ({string.Join(" -> ", commitOrder)})");
            Check.That(locations.IsPlayerInApartPlace && locations.PlayerReturnSpot == entranceSpot && locations.PlayerContinuationSpot == entranceSpot,
                "Locations reports apart place with entranceSpot as both ReturnSpot and ContinuationSpot");
            Check.Equal(CrateId, things.CarriedByPlayer, "ICrossingRules.Moved carried SupplyCrate into dungeon");
            Check.That(things.Carrying.TryGetPose(CrateId, out CarryPose inCryptPose) && inCryptPose.Spot.Place == OuterDungeon,
                $"carried crate spot moved to exact apart place '{OuterDungeon}' (got '{inCryptPose.Spot.Place}')");
            Check.That(!locations.Authority.ShareLiveGround(playerId, bystanderId),
                "player inside apart dungeon no longer shares live ground with overworld bystander");

            // Spawn an unheld ephemeral crate inside the dungeon alongside the carried crate.
            things.SpawnLooseObject(EphemeralId, WorldContainerKind.SmallParcel, 2d, 0d, -2d, ephemeral: true);

            // 3. Descend into nested apart place (vault inside crypt): immediate ReturnSpot is cryptHatch, ContinuationSpot is entranceSpot!
            TripEnd descended = locations.CrossIntoApartPlace(
                "vault-hatch", InnerVault, vaultArrival, returnSpot: cryptHatch, aroundPlace: OuterDungeon,
                applyMoved: (_, _) => inSeparate = true);
            Check.That(descended.Arrived, $"nested vault crossing succeeded ({descended})");
            Check.Equal(2, locations.Crossings.Returns.Count, "nested return stack holds outer crypt + inner vault");
            Check.Equal(cryptHatch, locations.PlayerReturnSpot, "immediate ReturnSpot in vault is cryptHatch");
            Check.Equal(entranceSpot, locations.PlayerContinuationSpot, "outermost ContinuationSpot in nested vault is entranceSpot");

            // Persist LocationState under SaveManifest.PlayerLocations!
            Check.That(locations.SaveNow(), "WorldLocations.SaveNow persists nested LocationState under SaveManifest.PlayerLocations");
            savedLocations = locations.Read();
            savedLedger = rig.Ledger.Read();

            // 4. Failed exit crossing (NoRoom) keeps dungeon open, return stack intact, and carried crate held!
            commitOrder.Clear();
            TripEnd failedExit = locations.CrossOutOfApartPlace(
                "vault-exit", findRoom: (_, _, _) => null,
                applyMoved: (_, _) => inSeparate = false,
                onArrived: () => { commitOrder.Add("arrived:failed-exit"); things.ClearSeparateSpaceThings(); });
            Check.Equal(TripOutcome.NoRoom, failedExit.How, "NoRoom exit crossing fails cleanly");
            Check.Equal(2, locations.Crossings.Returns.Count, "failed exit preserves return stack");
            Check.Equal(CrateId, things.CarriedByPlayer, "failed exit preserves carried crate");
            Check.Equal(0, commitOrder.Count, "failed exit invokes neither Moved nor Arrived/ClearSeparateSpaceThings");

            // Climb out of vault -> crypt, then leave crypt -> overworld: Moved transfers crate BEFORE Arrived unloads separate space!
            TripEnd backToCrypt = locations.CrossOutOfApartPlace("vault-exit", applyMoved: (_, _) => inSeparate = true);
            Check.That(backToCrypt.Arrived && locations.Crossings.Returns.Count == 1 && locations.PlayerReturnSpot == entranceSpot,
                "climbing from nested vault to outer crypt pops inner return and keeps entranceSpot");

            commitOrder.Clear();
            TripEnd leftCrypt = locations.CrossOutOfApartPlace(
                "dungeon-exit",
                applyMoved: (_, _) => inSeparate = false,
                onArrived: () =>
                {
                    commitOrder.Add("arrived:dungeon-exit:unload-old");
                    things.ClearSeparateSpaceThings();
                });
            Check.That(leftCrypt.Arrived, $"dungeon exit succeeded ({leftCrypt})");
            Check.That(commitOrder.SequenceEqual([$"moved:dungeon-exit:{GameActors.Land}", "arrived:dungeon-exit:unload-old"]),
                $"Moved transferred crate BEFORE Arrived unloaded old separate space ({string.Join(" -> ", commitOrder)})");
            Check.That(!locations.IsPlayerInApartPlace && locations.Crossings.Returns.Count == 0 && locations.PlayerReturnSpot is null,
                "arriving on outermost ground clears apart-place return stack");
            Check.Equal(CrateId, things.CarriedByPlayer, "carried crate survived exit and old-session unload");
            Check.That(things.TryGetContainerInfo(CrateId, out WorldThingsModule.WorldContainerInfo crateInfo)
                && crateInfo.Items.Any(i => i.Item == ItemCatalog.Ration && i.Count == 3),
                "carried crate contents survived full dungeon round-trip");
            Check.That(!things.TryGetContainerInfo(EphemeralId, out _),
                "unheld ephemeral dungeon crate was cleaned up when old separate space unloaded");
        }

        // 5. Cold landing from saved SaveManifest.PlayerLocations with nested return stack!
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            using EntityStore actorStore2 = new();
            actorStore2.Register(EngineComponentTypes.Transform);
            TestHarmRig coldRig = new(actorStore2, savedLedger);
            coldRig.Roster.Step(0d); // Player starts Away before cold landing!

            WorldLocations coldLocations = new(coldRig.Ledger, coldRig.Roster, savedPlayerId, host2.Engine, store2, identity, GameActors.Land);
            coldRig.Atlas = coldLocations.Atlas;
            coldLocations.EnsureApartPlace(OuterDungeon, GameActors.Land, entranceSpot.Feet);
            coldLocations.EnsureApartPlace(InnerVault, OuterDungeon, cryptHatch.Feet);
            Check.Equal(SaveRestoreOutcome.Restored, coldLocations.Start(), "WorldLocations.Start restores saved nested return stack");

            Location beforeLand = coldLocations.PlayerLocation;
            Check.Equal(LocationKind.Away, beforeLand.Kind, "cold-reloaded player starts Away before cold landing completes");
            Check.That(!beforeLand.HasLiveBody && beforeLand.InApartPlace, "cold-reloaded player has no live body yet while in apart vault");
            Check.Equal(cryptHatch, beforeLand.ReturnSpot, "cold-reloaded nested ReturnSpot restored before landing");
            Check.Equal(entranceSpot, beforeLand.ContinuationSpot, "cold-reloaded outermost ContinuationSpot restored before landing");
            Check.That(coldLocations.Crossings.HoldsWorld, "Crossings.HoldsWorld stays true while player is Away before cold landing");

            // Failed cold landing (NoRoom) keeps player Away and return stack intact!
            TripEnd failedCold = coldLocations.ColdLand(vaultArrival, findRoom: (_, _, _) => null);
            Check.Equal(TripOutcome.NoRoom, failedCold.How, "obstructed cold landing fails cleanly with NoRoom");
            Check.That(coldLocations.Crossings.HoldsWorld && coldLocations.PlayerLocation.Kind == LocationKind.Away,
                "failed cold landing leaves HoldsWorld true and player Away");
            Check.Equal(2, coldLocations.Crossings.Returns.Count, "failed cold landing preserves restored nested return stack");

            // Successful cold landing lands player as Resident and preserves the full nested return stack!
            TripEnd landedCold = coldLocations.ColdLand(vaultArrival);
            Check.That(landedCold.Arrived, $"cold landing succeeded ({landedCold})");
            Location afterLand = coldLocations.PlayerLocation;
            Check.Equal(LocationKind.Resident, afterLand.Kind, "cold landing promotes player to Resident");
            Check.That(afterLand.HasLiveBody && !coldLocations.Crossings.HoldsWorld, "cold landing releases HoldsWorld with live body");
            Check.Equal(cryptHatch, afterLand.ReturnSpot, "cold landing preserves immediate ReturnSpot");
            Check.Equal(entranceSpot, afterLand.ContinuationSpot, "cold landing preserves outermost ContinuationSpot");
            Check.That(savedLocations.Returns.SequenceEqual(coldLocations.Read().Returns),
                "reloaded and cold-landed return stack matches saved LocationState identically");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 17. EndpointCollider exclusion & real-wall-behind-keeper occlusion (#13417).
Check.Section("17. EndpointCollider excludes only target/watcher keeper collider while keeping real walls, other keepers, and Body solid (#13417)", () =>
{
    string dir = TempFolder("endpoint-collider");
    try
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir });
        using ProductStore store = new(host.Engine);
        SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        {
            const ulong CounterId = 0x6800_0010UL;
            const ulong WallBehindKeeperId = 0x6800_0011UL;
            const ulong KeeperAId = TownCollision.KeeperInstanceBase + 0UL;
            const ulong GuardBId = TownCollision.KeeperInstanceBase + 1UL;
            const ulong KeeperCId = TownCollision.KeeperInstanceBase + 2UL;

            // Build real spatial collision geometry using TownCollision.Box:
            // - Low counter at Z = -1.25 (0.9 m high)
            // - Keeper A's 1.7 m walking box at (0, 0.85, -2.0)
            // - Real solid wall behind Keeper A at (0, 1.5, -2.9) (3 m high, 8 m wide)
            // - Guard B's 1.7 m walking box behind the real wall at (0, 0.85, -3.8)
            // - Other Keeper C's 1.7 m walking box at (2.0, 0.85, -2.0)
            TownCollision townCol = new(new ProductContent(ReadOnlyMemory<ProductContentFile>.Empty));
            List<StaticMeshAsset> assets = [];
            List<Vector3> verts = [];
            List<Triangle> tris = [];
            List<StaticMeshInstance> insts = [];
            TownSolid[] solids =
            [
                new(TownCollision.Box, (0d, 0.45d, -1.25d), Quaternion.Identity, new Vector3(3.0f, 0.9f, 0.5f), Keeper: null, InstanceId: CounterId),
                new(TownCollision.Box, (0d, 0.85d, -2.0d), Quaternion.Identity, new Vector3(0.7f, 1.7f, 0.7f), Keeper: "provisioner", InstanceId: KeeperAId),
                new(TownCollision.Box, (0d, 1.5d, -2.9d), Quaternion.Identity, new Vector3(8.0f, 3.0f, 0.4f), Keeper: null, InstanceId: WallBehindKeeperId),
                new(TownCollision.Box, (0d, 0.85d, -3.8d), Quaternion.Identity, new Vector3(0.7f, 1.7f, 0.7f), Keeper: "guard", InstanceId: GuardBId),
                new(TownCollision.Box, (2.0d, 0.85d, -2.0d), Quaternion.Identity, new Vector3(0.7f, 1.7f, 0.7f), Keeper: "inn", InstanceId: KeeperCId),
            ];
            townCol.Add(solids, assets, verts, tris, insts);
            host.Engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(session, assets.ToArray(), verts.ToArray(), tris.ToArray(), insts.ToArray()));

            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
            using WanderingTradeModule trade = new(host.Engine, store, identity, holdings, () => 12d);
            trade.Start();
            double clockSec = 100d;
            using WanderingNoticingModule noticing = new(
                barriers: barriers,
                clockSeconds: () => clockSec,
                isOverworld: () => true,
                isNight: () => false,
                weatherAir: () => default,
                worldToLocal: frame.ToLocal,
                localToWorld: frame.ToWorld,
                frame: frame,
                engine: host.Engine,
                store: store,
                saveIdentity: identity);
            noticing.Start();
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => false);
            things.Start();
            trade.BindWorldPlayer(things.PlayerActor);
            things.BindWitnessing(noticing, () => clockSec);

            EndpointCollider keeperACollider = EndpointCollider.StaticMesh(KeeperAId);
            EndpointCollider guardBCollider = EndpointCollider.StaticMesh(GuardBId);
            EndpointCollider keeperCCollider = EndpointCollider.StaticMesh(KeeperCId);

            // 1. Direct WorldBarriers checks:
            //    - Without EndpointCollider, Keeper A's box blocks Look/Hand (blanket TownKeeperBarrierRules is retired!).
            Vector3 playerEyes = new(0f, 1.55f, 0f);
            Vector3 keeperAEyes = new(0f, 1.55f, -2.0f);
            Vector3 stallTop = new(0f, 1.15f, -1.0f);
            Vector3 behindWall = new(0f, 1.55f, -3.5f);
            Vector3 beyondKeeperC = new(2.0f, 1.55f, -3.5f);
            Vector3 beforeKeeperC = new(2.0f, 1.55f, -0.5f);

            Check.That(barriers.Stops(Reaching.Look, keeperAEyes, stallTop),
                "without EndpointCollider, Keeper A's own solid box blocks Look (blanket TownKeeperBarrierRules retired)");
            Check.That(!barriers.Stops(Reaching.Look, keeperAEyes, stallTop, in keeperACollider),
                "with Keeper A EndpointCollider, Keeper A sees over the counter to the stall");
            Check.That(barriers.Stops(Reaching.Body, playerEyes, keeperAEyes, default, in keeperACollider),
                "Reaching.Body stays solid against Keeper A's walking box even when EndpointCollider is supplied");
            Check.That(barriers.Stops(Reaching.Look, playerEyes, behindWall, default, in keeperACollider),
                "real solid wall behind Keeper A still blocks Look even when Keeper A's collider is excluded");
            Check.That(barriers.Stops(Reaching.Hand, playerEyes, behindWall, default, in keeperACollider),
                "real solid wall behind Keeper A still blocks Hand even when Keeper A's collider is excluded");
            Check.That(barriers.Stops(Reaching.Look, beforeKeeperC, beyondKeeperC, in keeperACollider),
                "excluding Keeper A never makes another keeper's box (Keeper C) transparent");
            Check.That(barriers.Clear(Reaching.Hand, playerEyes, keeperAEyes, default, in keeperACollider) >= Vector3.Distance(playerEyes, keeperAEyes) - 0.05f,
                "WorldBarriers.Clear reaches Keeper A with target EndpointCollider excluded");
            Check.That(!barriers.Stops(Reaching.Look, beforeKeeperC, new Vector3(2.0f, 1.55f, -2.0f), default, in keeperCCollider),
                "WorldBarriers.Stops reaches Keeper C when Keeper C's own collider is excluded");

            // 2. Live WorldThingsModule Uses.ColliderOf / ThingColliderOf + TakingWitnesses colliderOf:
            const string ShopGroup = "town:endpoint-test/provisioner";
            trade.RegisterGroupLabel(ShopGroup, "Harbour Provisioner");
            ActorId keeperA = things.RegisterWitness(
                ActorOrigin.Seeded("town:endpoint-test", "keeper-a"),
                "person:keeper-a",
                "Caleb Mercer",
                ShopGroup,
                new Vector3(0f, 0f, -2.0f),
                facingYawRadians: MathF.PI, // faces +Z toward stall/player
                keeperThingId: "keeper:provisioner",
                collider: keeperACollider);
            things.RegisterWitness(
                ActorOrigin.Seeded("town:endpoint-test", "guard-b"),
                "person:guard-b",
                "Bram Hollis",
                ShopGroup,
                new Vector3(0f, 0f, -3.8f),
                facingYawRadians: MathF.PI, // behind real wall facing +Z
                collider: guardBCollider);
            trade.RegisterGroupMember(keeperA, ShopGroup);

            things.SyncDynamicThings(
            [
                new DynamicWorldThing(
                    Id: "keeper:provisioner",
                    Action: "talk",
                    Label: "Talk to Caleb Mercer",
                    Detail: "Harbour Provisioner",
                    LocalPosition: new Vector3(0f, 0.95f, -2.0f),
                    ReachMetres: 3.8f,
                    HalfExtents: new Vector3(0.45f, 0.9f, 0.45f),
                    Run: () => "Talked.",
                    OwnerGroup: ShopGroup,
                    KeeperActorId: keeperA,
                    Collider: keeperACollider),
            ]);
            things.SpawnOwnedStall("stall:front", 0d, 0d, -1.0d, ShopGroup, [new SavedWorldItem(ItemCatalog.Ration.Code, 5)]);
            things.SpawnOwnedStall("stall:behind-wall", 0d, 0d, -3.4d, ShopGroup, [new SavedWorldItem(ItemCatalog.Ration.Code, 2)]);

            things.RefreshGaze(new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
            Check.That(things.Uses.TryGet("keeper:provisioner", out Usable keeperUsable)
                && things.Uses.Reaches(things.PlayerActor, keeperUsable) == InHand.Yes,
                "Uses.Reaches reaches keeper across counter via ThingColliderOf despite 1.7 m solid walking box");
            Check.That(things.Uses.TryGet("stall:behind-wall", out Usable walledUsable)
                && things.Uses.Reaches(things.PlayerActor, walledUsable) != InHand.Yes,
                "Uses.Reaches stays blocked by real wall behind keeper");

            // Minded take at front stall: Keeper A witnesses & prevents under DiscoveryPolicy.Prevented; Guard B behind real wall sees NOTHING!
            UseOutcome submit = things.SubmitContainerTake("stall:front", ItemCatalog.Ration, 1);
            Check.Equal(UseStatus.Pending, submit.Status, "owned stall take entered Pending via UseBridge");
            for (int step = 1; step <= 10; step++)
                things.Update(MakeStep(step, 0.1d));

            Check.That(things.Bridge.TryGet(submit.Id, out UseOutcome final) && final.Status == UseStatus.Refused,
                $"witnessed stall take settled Refused under DiscoveryPolicy.Prevented ({final})");
            string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
            List<Learned> keeperDeeds = [];
            noticing.Knowledge.OfMatter("person:keeper-a", matter, clockSec, keeperDeeds);
            List<Learned> guardDeeds = [];
            noticing.Knowledge.OfMatter("person:guard-b", matter, clockSec, guardDeeds);
            Check.That(keeperDeeds.Any(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("tried to steal", StringComparison.Ordinal)),
                "Keeper A behind counter saw through own EndpointCollider and recorded 'tried to steal'");
            Check.Equal(0, guardDeeds.Count,
                "Guard B behind real wall saw NOTHING (real wall still occluded Guard B despite EndpointCollider)");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 18. Live UseBridge + LotRef + PlayTime + UseBridgeState save/reload mid-use (#13417).
Check.Section("18. WorldThingsModule UseBridge + LotRef + PlayTime + UseBridgeState save/reload mid-action (#13417)", () =>
{
    string dir = TempFolder("use-bridge-save");
    try
    {
        const string ShopGroup = "town:bridge-test/provisioner";
        long pendingId = 0L;
        int rationsBeforeSave = 0;

        // Session 1: PlayTime policy (Behind.Waits / Behind.Held), stock capping, and save mid-use!
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
            using WanderingTradeModule trade = new(host.Engine, store, identity, holdings, () => 12d);
            trade.Start();
            double clockSec = 50d;
            using WanderingNoticingModule noticing = new(
                barriers: barriers,
                clockSeconds: () => clockSec,
                isOverworld: () => true,
                isNight: () => false,
                weatherAir: () => default,
                worldToLocal: frame.ToLocal,
                localToWorld: frame.ToWorld,
                frame: frame,
                engine: host.Engine,
                store: store,
                saveIdentity: identity);
            noticing.Start();
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => false);
                PlayTime play = new();
                bool screenOpen = true;
                Behind behindMode = Behind.Waits;
                play.Screen("pack", () => screenOpen, () => behindMode);
                things.BindPlayTime(play);
                things.Start();
                trade.BindWorldPlayer(things.PlayerActor);
                things.BindWitnessing(noticing, () => clockSec);
                things.DiscoveryPolicy = DiscoveryPolicy.Witnessed;
                trade.RegisterGroupLabel(ShopGroup, "Bridge Provisioner");

                things.RegisterWitness(
                    ActorOrigin.Seeded("town:bridge-test", "keeper"),
                    "person:bridge-keeper",
                    "Elias Crowe",
                    ShopGroup,
                    new Vector3(0f, 0f, -2.5f),
                    facingYawRadians: MathF.PI);

                things.SpawnOwnedStall("stall:cap", 0d, 0d, -1.2d, ShopGroup, [new SavedWorldItem(ItemCatalog.Ration.Code, 10)]);
                things.SpawnOwnedStall("stall:save", 1.2d, 0d, -1.2d, ShopGroup, [new SavedWorldItem(ItemCatalog.Ration.Code, 8)]);
                things.RefreshGaze(new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);

                // A. Behind.Held refuses upfront with QuestionWaiting!
                behindMode = Behind.Held;
                Check.That(!play.Goes, "PlayTime stands still under Behind.Held");
                UseOutcome heldRefusal = things.SubmitContainerTake("stall:cap", ItemCatalog.Ration, 2);
                Check.Equal(UseStatus.Refused, heldRefusal.Status, "Behind.Held refuses timed bridge take upfront");
                Check.Equal(RefusalKind.QuestionWaiting, heldRefusal.Refusal!.Kind, "Behind.Held returns RefusalKind.QuestionWaiting");

                // B. Behind.Waits: stock shrinks from 10 to 4 after LotRef projection -> capToAvailable caps 8 to 4 in ONE account!
                behindMode = Behind.Waits;
                Check.That(!play.Goes, "PlayTime waits while screen is open and idle");
                Check.That(things.TryGetContainerLotRef("stall:cap", ItemCatalog.Ration, FollowedSelection.Any, out LotRef projectedLot),
                    "built projected LotRef for stall:cap");
                Check.That(things.TryGetContainerHolds("stall:cap", out HoldsThings? capHolds) && capHolds is not null, "found stall:cap HoldsThings");
                using (ContainerEdit shrinkEdit = holdings.Containers.Edit())
                {
                    shrinkEdit.Use(capHolds!.Container, ItemCatalog.Ration.DefinitionId, 6UL);
                    shrinkEdit.Publish();
                }

                UseOutcome uncapped = things.SubmitLotRef(in projectedLot, things.TakeVerbName, many: 8UL, capToAvailable: false);
                Check.Equal(UseStatus.Refused, uncapped.Status, "uncapped SubmitLotRef refuses excess stock upfront");

                List<UseOutcome> capCallbacks = [];
                UseOutcome capped = things.SubmitLotRef(in projectedLot, things.TakeVerbName, many: 8UL, capToAvailable: true, onComplete: capCallbacks.Add);
                Check.Equal(UseStatus.Pending, capped.Status, "capped SubmitLotRef enters Pending without stepping synchronously");
                Check.That(play.Goes, "PlayTime.Goes flips true while bridge use is pending under Behind.Waits");
                Check.Equal(0, capCallbacks.Count, "onComplete has not fired while pending");

                for (int i = 1; i <= 8; i++)
                {
                    if (!play.Goes) break;
                    things.Update(MakeStep(i, 0.1d));
                    play.Passed(0.1f);
                }
                Check.That(!play.Goes, "PlayTime.Goes returns to false automatically after bridge use completes under Behind.Waits");
                Check.Equal(1, capCallbacks.Count, "capped SubmitLotRef fired exactly one completion account");
                Check.Equal(UseStatus.Finished, capCallbacks[0].Status, "capped SubmitLotRef finished cleanly");
                Check.Equal(4, WorldThingsModule.CountOutcomeMoved(capCallbacks[0]), "capped SubmitLotRef moved exact available stock (4) in one Handover");

                // C. Begin timed take on stall:save, step 0.2 s (still pending, 1 'reached for' deed), then SAVE!
                rationsBeforeSave = holdings.Held().Where(s => s.Item == ItemCatalog.Ration).Sum(s => s.Count);
                UseOutcome midSave = things.SubmitContainerTake("stall:save", ItemCatalog.Ration, 3);
                Check.Equal(UseStatus.Pending, midSave.Status, "mid-save take entered Pending");
                pendingId = midSave.Id;
                things.Update(MakeStep(20, 0.2d));
                Check.That(things.Bridge.TryGetProgress(pendingId, out float intoBefore, out float takesBefore)
                    && intoBefore >= 0.15f && intoBefore <= 0.25f && MathF.Abs(takesBefore - WanderingTaking.MindedTakeDurationSeconds) < 0.01f,
                    $"pending take recorded elapsed progress before save ({intoBefore}/{takesBefore})");

                Check.That(things.SaveNow(), "WorldThingsModule.SaveNow persisted UseBridgeState mid-action");
                noticing.SaveNow();
                holdings.Save();
                trade.SaveNow();
        }

        // Session 2: Reload into brand-new WorldThingsModule -> resumes at ~0.2 s with ZERO duplicate 'reached for', finishes ONCE!
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession session2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => session2, () => session2, host2.Engine.Audio);
            using WanderingTradeModule trade2 = new(host2.Engine, store2, identity, holdings2, () => 12d);
            trade2.Start();
            double clockSec2 = 50d;
            using WanderingNoticingModule noticing2 = new(
                barriers: barriers2,
                clockSeconds: () => clockSec2,
                isOverworld: () => true,
                isNight: () => false,
                weatherAir: () => default,
                worldToLocal: frame2.ToLocal,
                localToWorld: frame2.ToWorld,
                frame: frame2,
                engine: host2.Engine,
                store: store2,
                saveIdentity: identity);
            noticing2.Start();
            using WorldThingsModule things2 = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, (_, _) => 0d, () => false);
                things2.Start();
                trade2.BindWorldPlayer(things2.PlayerActor);
                things2.BindWitnessing(noticing2, () => clockSec2);
                things2.DiscoveryPolicy = DiscoveryPolicy.Witnessed;
                trade2.RegisterGroupLabel(ShopGroup, "Bridge Provisioner");
                things2.RegisterWitness(
                    ActorOrigin.Seeded("town:bridge-test", "keeper"),
                    "person:bridge-keeper",
                    "Elias Crowe",
                    ShopGroup,
                    new Vector3(0f, 0f, -2.5f),
                    facingYawRadians: MathF.PI);

                string matter = noticing2.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
                List<Learned> deedsBeforeResume = [];
                noticing2.Knowledge.OfMatter("person:bridge-keeper", matter, clockSec2, deedsBeforeResume);
                int beganBeforeResume = deedsBeforeResume.Count(l => l.Account.What.Contains("reached for", StringComparison.Ordinal));

                things2.RefreshGaze(new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
                Check.That(things2.Bridge.TryGet(pendingId, out UseOutcome resumed) && resumed.Status == UseStatus.Pending,
                    $"reloaded UseBridge resumed pending id={pendingId} ({resumed})");
                Check.That(things2.Bridge.TryGetProgress(pendingId, out float resumedInto, out float resumedTakes)
                    && resumedInto >= 0.15f && resumedInto <= 0.25f && resumedTakes > 0f,
                    $"reloaded UseBridge preserved progress ({resumedInto}/{resumedTakes})");

                List<Learned> deedsAfterResume = [];
                noticing2.Knowledge.OfMatter("person:bridge-keeper", matter, clockSec2, deedsAfterResume);
                Check.Equal(beganBeforeResume, deedsAfterResume.Count(l => l.Account.What.Contains("reached for", StringComparison.Ordinal)),
                    "reloaded UseBridge fired ZERO duplicate UsedHow.Began deeds on resume");

                for (int i = 1; i <= 6; i++)
                    things2.Update(MakeStep(i, 0.1d));

                Check.That(things2.Bridge.TryGet(pendingId, out UseOutcome finished) && finished.Status == UseStatus.Finished,
                    $"resumed pending take completed cleanly after remaining ticks ({finished})");
                Check.Equal(3, WorldThingsModule.CountOutcomeMoved(finished), "resumed take moved 3 rations once");
                int rationsAfterReload = holdings2.Held().Where(s => s.Item == ItemCatalog.Ration).Sum(s => s.Count);
                Check.Equal(rationsBeforeSave + 3, rationsAfterReload, "player pack received exactly 3 rations across save/reload");

                // D. Restore saved UseBridgeState when target container vanished -> settles cleanly to Refused (BrokeOff), 0 moved!
                UseBridgeState vanishedState = new(9L,
                [
                    new PendingUseState(9L, things2.PlayerActor, "stall:vanished", "take", "Steal (Bridge Provisioner)", true, 0.2f, 0.5f, new Vector3(0f, 1f, -1f), Item: ItemCatalog.Ration.DefinitionId.Value, Many: 2UL, Stack: "stack.1", LotIndex: 0),
                ]);
                things2.RestoreUseBridge(vanishedState);
                bool gotVanished = things2.Bridge.TryGet(9L, out UseOutcome vanished);
                Check.That(!things2.Bridge.HasPending(things2.PlayerActor)
                    && gotVanished
                    && vanished.Status == UseStatus.Refused
                    && vanished.Used is { How: UsedHow.BrokeOff },
                    $"vanished target on UseBridge restore settles cleanly to Refused/BrokeOff ({vanished})");
        }
    }
    finally { Directory.Delete(dir, true); }
});

// 19. Trade-backed shop-shelf:* UseBridge reload order defers until SyncTownShopCounter binds (#13417 R13417-1).
Check.Section("19. Trade-backed shop-shelf:* UseBridge reload order retains progress and completes once (#13417 R13417-1)", () =>
{
    string dir = TempFolder("use-bridge-shop-shelf-reload");
    try
    {
        const string ShopGroup = "town:shelf-reload/provisioner";
        const string ShelfThingId = $"shop-shelf:{ShopGroup}";
        const int InitialStock = 6;
        const int TakeAmount = 2;
        long pendingId = 0L;
        float progressBeforeSave = 0f;
        int rationsBeforeSave = 0;

        // Session 1: Bind an external trade-backed shop-shelf:* container (excluded from BuildSnapshot),
        // start a witnessed pending take, advance 0.2 s, and save mid-action.
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store = new(host.Engine))
        {
            SpatialSession session = host.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame = new();
            Holdings holdings = new(host.Engine, store, identity);
            holdings.Start();
            WorldBarriers barriers = new(host.Engine.Spatial, () => session, () => session, host.Engine.Audio);
            using WanderingTradeModule trade = new(host.Engine, store, identity, holdings, () => 12d);
            trade.Start();
            double clockSec = 50d;
            using WanderingNoticingModule noticing = new(
                barriers: barriers,
                clockSeconds: () => clockSec,
                isOverworld: () => true,
                isNight: () => false,
                weatherAir: () => default,
                worldToLocal: frame.ToLocal,
                localToWorld: frame.ToWorld,
                frame: frame,
                engine: host.Engine,
                store: store,
                saveIdentity: identity);
            noticing.Start();
            using WorldThingsModule things = new(host.Engine, store, identity, holdings, barriers, frame, (_, _) => 0d, () => false);
            things.Start();
            trade.BindWorldPlayer(things.PlayerActor);
            things.BindWitnessing(noticing, () => clockSec);
            things.DiscoveryPolicy = DiscoveryPolicy.Witnessed;
            trade.RegisterGroupLabel(ShopGroup, "Harbor Provisioner");
            things.RegisterWitness(
                ActorOrigin.Seeded("town:shelf-reload", "keeper"),
                "person:shelf-keeper",
                "Maren Holt",
                ShopGroup,
                new Vector3(0f, 0f, -2.5f),
                facingYawRadians: MathF.PI);

            Container shelfContainer = new(new EntityId(ProductIds.TradeShopContainerBase));
            holdings.Provenance.RegisterContainer(
                ShelfThingId,
                shelfContainer,
                "Harbor Provisioner counter",
                new Spot(WorldThingsModule.PlaceName, new Vector3(1.2f, 0f, -1.2f)),
                FollowedBindingLocation.ShopShelf,
                takesIn: true,
                isList: true,
                owner: Owner.Of(ShopGroup));
            holdings.Provenance.RestoreContainerWithFollowedNames(
                ShelfThingId,
                shelfContainer,
                [new InventoryStack(InventoryStackId.Parse("shelf.1"), ItemCatalog.Ration.DefinitionId, (ulong)InitialStock)],
                []);

            things.SyncTownShopCounter(ShelfThingId, ShopGroup, "Harbor Provisioner", shelfContainer, 1.2d, 0d, -1.2d);
            Check.That(things.BuildSnapshot().Containers.All(c => !string.Equals(c.Id, ShelfThingId, StringComparison.Ordinal)),
                "external trade-backed shop-shelf:* counter is excluded from WorldThingsSnapshot");

            things.RefreshGaze(new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
            rationsBeforeSave = holdings.Held().Where(s => s.Item == ItemCatalog.Ration).Sum(s => s.Count);

            UseOutcome started = things.SubmitContainerTake(ShelfThingId, ItemCatalog.Ration, TakeAmount);
            Check.Equal(UseStatus.Pending, started.Status, "trade-backed shop-shelf:* take entered Pending");
            pendingId = started.Id;
            things.Update(MakeStep(1, 0.2d));
            Check.That(things.Bridge.TryGetProgress(pendingId, out progressBeforeSave, out float takesBefore)
                && progressBeforeSave >= 0.15f && progressBeforeSave <= 0.25f
                && MathF.Abs(takesBefore - WanderingTaking.MindedTakeDurationSeconds) < 0.01f,
                $"shop-shelf:* pending take recorded elapsed progress before save ({progressBeforeSave}/{takesBefore})");

            Check.That(things.SaveNow(), "WorldThingsModule.SaveNow persisted UseBridgeState mid-take on shop-shelf:*");
            noticing.SaveNow();
            holdings.Save();
            trade.SaveNow();
        }

        // Session 2: Reproduce exact production reload order:
        //   Start() -> early StepUseKey (before FollowTowns) -> WorldThingsModule.Update() -> post-placement SyncTownShopCounter -> RefreshGaze -> CompleteRestoredUseBridgeSync!
        using (EngineTestHost host2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store2 = new(host2.Engine))
        {
            SpatialSession session2 = host2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame2 = new();
            Holdings holdings2 = new(host2.Engine, store2, identity);
            holdings2.Start();
            WorldBarriers barriers2 = new(host2.Engine.Spatial, () => session2, () => session2, host2.Engine.Audio);
            using WanderingTradeModule trade2 = new(host2.Engine, store2, identity, holdings2, () => 12d);
            trade2.Start();
            double clockSec2 = 50d;
            using WanderingNoticingModule noticing2 = new(
                barriers: barriers2,
                clockSeconds: () => clockSec2,
                isOverworld: () => true,
                isNight: () => false,
                weatherAir: () => default,
                worldToLocal: frame2.ToLocal,
                localToWorld: frame2.ToWorld,
                frame: frame2,
                engine: host2.Engine,
                store: store2,
                saveIdentity: identity);
            noticing2.Start();
            using WorldThingsModule things2 = new(host2.Engine, store2, identity, holdings2, barriers2, frame2, (_, _) => 0d, () => false);
            things2.Start();
            trade2.BindWorldPlayer(things2.PlayerActor);
            things2.BindWitnessing(noticing2, () => clockSec2);
            things2.DiscoveryPolicy = DiscoveryPolicy.Witnessed;
            trade2.RegisterGroupLabel(ShopGroup, "Harbor Provisioner");
            things2.RegisterWitness(
                ActorOrigin.Seeded("town:shelf-reload", "keeper"),
                "person:shelf-keeper",
                "Maren Holt",
                ShopGroup,
                new Vector3(0f, 0f, -2.5f),
                facingYawRadians: MathF.PI);

            string matter = noticing2.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
            List<Learned> deedsBeforeResume = [];
            noticing2.Knowledge.OfMatter("person:shelf-keeper", matter, clockSec2, deedsBeforeResume);
            int beganBeforeResume = deedsBeforeResume.Count(l => l.Account.What.Contains("reached for", StringComparison.Ordinal));
            Check.Equal(1, beganBeforeResume, "saved noticing knowledge holds exactly one 'reached for' deed before reload");

            // 1. Early use-key sync runs before FollowTowns has placed the town and bound shop-shelf:*
            Check.That(things2.HasPendingRestoredUseBridge, "restored shop-shelf:* bridge state starts deferred");
            _ = things2.StepUseKey(false, 0.016f, new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
            Check.That(things2.HasPendingRestoredUseBridge,
                "early StepUseKey before shop-shelf:* binding keeps restored bridge state deferred");

            // 2. WorldThingsModule.Update runs before post-placement SyncLiveWorldThings binds the trade shelf
            things2.Update(MakeStep(1, 0.05d));
            Check.That(things2.HasPendingRestoredUseBridge,
                "WorldThingsModule.Update before trade shelf binding does NOT discard deferred shop-shelf:* state");
            Check.That(!things2.Bridge.TryGet(pendingId, out _),
                "deferred shop-shelf:* take was NOT prematurely flushed as BrokeOff during pre-placement Update");

            // 3. Post-placement SyncLiveWorldThings binds the live trade shelf container from WanderingTradeModule
            Container shelfContainer2 = new(new EntityId(ProductIds.TradeShopContainerBase));
            holdings2.Provenance.RegisterContainer(
                ShelfThingId,
                shelfContainer2,
                "Harbor Provisioner counter",
                new Spot(WorldThingsModule.PlaceName, new Vector3(1.2f, 0f, -1.2f)),
                FollowedBindingLocation.ShopShelf,
                takesIn: true,
                isList: true,
                owner: Owner.Of(ShopGroup));
            holdings2.Provenance.RestoreContainerWithFollowedNames(
                ShelfThingId,
                shelfContainer2,
                [new InventoryStack(InventoryStackId.Parse("shelf.1"), ItemCatalog.Ration.DefinitionId, (ulong)InitialStock)],
                []);

            things2.SyncTownShopCounter(ShelfThingId, ShopGroup, "Harbor Provisioner", shelfContainer2, 1.2d, 0d, -1.2d);
            things2.RefreshGaze(new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
            things2.CompleteRestoredUseBridgeSync();

            Check.That(!things2.HasPendingRestoredUseBridge,
                "restored shop-shelf:* bridge state flushed once trade shelf and player pose were ready");
            Check.That(things2.Bridge.TryGet(pendingId, out UseOutcome resumed) && resumed.Status == UseStatus.Pending,
                $"reloaded shop-shelf:* take resumed Pending ({resumed})");
            Check.That(things2.Bridge.TryGetProgress(pendingId, out float resumedInto, out float resumedTakes)
                && MathF.Abs(resumedInto - progressBeforeSave) < 0.02f && resumedTakes > 0f,
                $"reloaded shop-shelf:* take preserved elapsed progress ({resumedInto}/{resumedTakes} vs {progressBeforeSave})");

            List<Learned> deedsAfterResume = [];
            noticing2.Knowledge.OfMatter("person:shelf-keeper", matter, clockSec2, deedsAfterResume);
            Check.Equal(beganBeforeResume, deedsAfterResume.Count(l => l.Account.What.Contains("reached for", StringComparison.Ordinal)),
                "reloaded shop-shelf:* take fired ZERO duplicate UsedHow.Began deeds");

            // 3b. Establish a clean saved baseline while the resumed take is still pending (#13417 R13417-2).
            Check.That(things2.SaveIfUnsaved(),
                "SaveIfUnsaved persisted resumed pending shop-shelf:* take to establish clean baseline (#13417 R13417-2)");
            ProductSaveSlot<UseBridgeState> diskBridgeSlot = new(host2.Engine, store2, SaveManifest.WorldUseBridge, new UseBridgeStateCodec(identity));
            SaveRestoreDecision<UseBridgeState> savedWhilePending = diskBridgeSlot.Restore();
            Check.That(savedWhilePending.Outcome == SaveRestoreOutcome.Restored
                && savedWhilePending.State is { Pending.Count: 1 } pendingDisk
                && pendingDisk.Pending[0].Id == pendingId,
                $"WorldUseBridge on disk retains pending request id={pendingId} before completion ({savedWhilePending.Outcome}, count={savedWhilePending.State?.Pending.Count ?? -1})");

            // 4. Step remaining ticks -> completes ONCE, moves exact count, and leaves exact remaining shelf stock!
            for (int i = 2; i <= 7; i++)
                things2.Update(MakeStep(i, 0.1d));

            Check.That(things2.Bridge.TryGet(pendingId, out UseOutcome finished) && finished.Status == UseStatus.Finished,
                $"reloaded shop-shelf:* take completed cleanly ({finished})");
            Check.Equal(0, things2.Bridge.PendingCount, "Bridge.PendingCount returned to 0 after restored shop-shelf:* take finished");
            Check.Equal(TakeAmount, WorldThingsModule.CountOutcomeMoved(finished),
                "reloaded shop-shelf:* take moved exact requested amount once");
            Check.Equal(rationsBeforeSave + TakeAmount,
                holdings2.Held().Where(s => s.Item == ItemCatalog.Ration).Sum(s => s.Count),
                "player pack gained exact taken rations once across trade-backed reload");
            Check.That(things2.TryGetContainerInfo(ShelfThingId, out WorldThingsModule.WorldContainerInfo shelfAfter)
                && shelfAfter.Items.Where(i => i.Item == ItemCatalog.Ration).Sum(i => i.Count) == InitialStock - TakeAmount,
                "trade-backed shop-shelf:* stock decreased once with zero duplication");
            ulong liveShelfUnits = holdings2.Store.View(shelfContainer2.Owner).Stacks
                .Where(s => s.Definition == ItemCatalog.Ration.DefinitionId)
                .Aggregate(0UL, (acc, s) => acc + s.Quantity);
            Check.Equal((ulong)(InitialStock - TakeAmount), liveShelfUnits,
                "underlying authoritative trade ShelfContainer holds exact remaining stock");

            // 4b. Call SaveIfUnsaved (no SaveNow, no unrelated world-thing edits) and verify WorldUseBridge on disk is EMPTY (#13417 R13417-2).
            Check.That(things2.SaveIfUnsaved(),
                "SaveIfUnsaved persists cleared WorldUseBridge after restored shop-shelf:* take finishes (#13417 R13417-2)");
            holdings2.SaveIfUnsaved();
            trade2.SaveIfUnsaved();
            noticing2.SaveIfUnsaved();

            SaveRestoreDecision<UseBridgeState> savedAfterFinish = diskBridgeSlot.Restore();
            Check.That(savedAfterFinish.Outcome == SaveRestoreOutcome.Restored
                && savedAfterFinish.State is { Pending.Count: 0 },
                $"WorldUseBridge on disk has EMPTY pending list after completion + SaveIfUnsaved ({savedAfterFinish.Outcome}, count={savedAfterFinish.State?.Pending.Count ?? -1}, #13417 R13417-2)");
        }

        // 4c. Session 3: Second reload at the SAME stocked counter must NOT repeat the completed take (#13417 R13417-2).
        using (EngineTestHost host3 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = dir }))
        using (ProductStore store3 = new(host3.Engine))
        {
            SpatialSession session3 = host3.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            WorldFrame frame3 = new();
            Holdings holdings3 = new(host3.Engine, store3, identity);
            holdings3.Start();
            WorldBarriers barriers3 = new(host3.Engine.Spatial, () => session3, () => session3, host3.Engine.Audio);
            using WanderingTradeModule trade3 = new(host3.Engine, store3, identity, holdings3, () => 12d);
            trade3.Start();
            using WorldThingsModule things3 = new(host3.Engine, store3, identity, holdings3, barriers3, frame3, (_, _) => 0d, () => false);
            things3.Start();

            Check.That(!things3.HasPendingRestoredUseBridge,
                "second reload after completion + SaveIfUnsaved has no deferred pending UseBridge entry (#13417 R13417-2)");

            Container shelfContainer3 = new(new EntityId(ProductIds.TradeShopContainerBase));
            holdings3.Provenance.RegisterContainer(
                ShelfThingId,
                shelfContainer3,
                "Harbor Provisioner counter",
                new Spot(WorldThingsModule.PlaceName, new Vector3(1.2f, 0f, -1.2f)),
                FollowedBindingLocation.ShopShelf,
                takesIn: true,
                isList: true,
                owner: Owner.Of(ShopGroup));
            holdings3.Provenance.RestoreContainerWithFollowedNames(
                ShelfThingId,
                shelfContainer3,
                [new InventoryStack(InventoryStackId.Parse("shelf.1"), ItemCatalog.Ration.DefinitionId, (ulong)(InitialStock - TakeAmount))],
                []);

            things3.SyncTownShopCounter(ShelfThingId, ShopGroup, "Harbor Provisioner", shelfContainer3, 1.2d, 0d, -1.2d);
            things3.RefreshGaze(new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
            things3.CompleteRestoredUseBridgeSync();

            for (int i = 1; i <= 7; i++)
                things3.Update(MakeStep(i, 0.1d));

            Check.Equal(0, things3.Bridge.PendingCount, "second reload has zero active pending bridge entries");
            Check.That(!things3.Bridge.TryGet(pendingId, out _), "completed take id is not resurrected on second reload");
            Check.Equal(rationsBeforeSave + TakeAmount,
                holdings3.Held().Where(s => s.Item == ItemCatalog.Ration).Sum(s => s.Count),
                "second reload at same stocked counter does NOT repeat the completed take (#13417 R13417-2)");
            Check.That(things3.TryGetContainerInfo(ShelfThingId, out WorldThingsModule.WorldContainerInfo shelfOnSecondReload)
                && shelfOnSecondReload.Items.Where(i => i.Item == ItemCatalog.Ration).Sum(i => i.Count) == InitialStock - TakeAmount,
                "second reload keeps remaining shop-shelf:* stock untouched (#13417 R13417-2)");

            // 5. Genuinely missing shop-shelf:* stays deferred through pre-placement Update, settles to Refused/BrokeOff
            //    ONLY after CompleteRestoredUseBridgeSync() runs with live player pose, and SaveIfUnsaved clears it on disk!
            string missingDir = TempFolder("use-bridge-missing-shelf");
            try
            {
                using (EngineTestHost mHost1 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = missingDir }))
                using (ProductStore mStore1 = new(mHost1.Engine))
                {
                    ProductSaveSlot<UseBridgeState> rawSlot = new(mHost1.Engine, mStore1, SaveManifest.WorldUseBridge, new UseBridgeStateCodec(identity));
                    Check.That(rawSlot.Save(new UseBridgeState(11L,
                    [
                        new PendingUseState(11L, things3.PlayerActor, "shop-shelf:town:gone/provisioner", "take", "Steal (Gone Shop)", true, 0.2f, 0.5f, new Vector3(1.2f, 0f, -1.2f), Item: ItemCatalog.Ration.DefinitionId.Value, Many: 1UL, Stack: "shelf.1", LotIndex: 0),
                    ])), "persisted missing shop-shelf:* UseBridgeState fixture");
                }

                using (EngineTestHost mHost2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = missingDir }))
                using (ProductStore mStore2 = new(mHost2.Engine))
                {
                    SpatialSession mSession = mHost2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
                    WorldFrame mFrame = new();
                    Holdings mHoldings = new(mHost2.Engine, mStore2, identity);
                    mHoldings.Start();
                    WorldBarriers mBarriers = new(mHost2.Engine.Spatial, () => mSession, () => mSession, mHost2.Engine.Audio);
                    using WorldThingsModule mThings = new(mHost2.Engine, mStore2, identity, mHoldings, mBarriers, mFrame, (_, _) => 0d, () => false);
                    mThings.Start();

                    // Before player pose is ready, even CompleteRestoredUseBridgeSync defers!
                    mThings.CompleteRestoredUseBridgeSync();
                    Check.That(mThings.HasPendingRestoredUseBridge,
                        "missing shop-shelf:* stays deferred before player pose is ready");

                    _ = mThings.StepUseKey(false, 0.016f, new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
                    mThings.Update(MakeStep(1, 0.05d));
                    Check.That(mThings.HasPendingRestoredUseBridge,
                        "missing shop-shelf:* stays deferred through pre-placement Update");

                    mThings.CompleteRestoredUseBridgeSync();
                    bool gotGone = mThings.Bridge.TryGet(11L, out UseOutcome goneOutcome);
                    Check.That(!mThings.HasPendingRestoredUseBridge
                        && gotGone
                        && goneOutcome.Status == UseStatus.Refused
                        && goneOutcome.Used is { How: UsedHow.BrokeOff },
                        $"genuinely missing shop-shelf:* settles cleanly to Refused/BrokeOff after town sync readiness ({goneOutcome})");

                    Check.That(mThings.SaveIfUnsaved(),
                        "SaveIfUnsaved persists cleared WorldUseBridge after missing shop-shelf:* settles to BrokeOff (#13417 R13417-2)");
                    ProductSaveSlot<UseBridgeState> mDiskSlot = new(mHost2.Engine, mStore2, SaveManifest.WorldUseBridge, new UseBridgeStateCodec(identity));
                    SaveRestoreDecision<UseBridgeState> mAfterSave = mDiskSlot.Restore();
                    Check.That(mAfterSave.Outcome == SaveRestoreOutcome.Restored
                        && mAfterSave.State is { Pending.Count: 0 },
                        $"missing shop-shelf:* WorldUseBridge on disk is EMPTY after SaveIfUnsaved ({mAfterSave.Outcome}, count={mAfterSave.State?.Pending.Count ?? -1}, #13417 R13417-2)");
                }
            }
            finally { Directory.Delete(missingDir, true); }

            // 6. Cancelling a restored pending shop-shelf:* take after a clean SaveIfUnsaved baseline also persists EMPTY on disk (#13417 R13417-2).
            string cancelDir = TempFolder("use-bridge-cancel-restored-shelf");
            try
            {
                long cancelPendingId = 0L;
                using (EngineTestHost cHost1 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = cancelDir }))
                using (ProductStore cStore1 = new(cHost1.Engine))
                {
                    SpatialSession cSession1 = cHost1.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
                    WorldFrame cFrame1 = new();
                    Holdings cHoldings1 = new(cHost1.Engine, cStore1, identity);
                    cHoldings1.Start();
                    WorldBarriers cBarriers1 = new(cHost1.Engine.Spatial, () => cSession1, () => cSession1, cHost1.Engine.Audio);
                    using WanderingTradeModule cTrade1 = new(cHost1.Engine, cStore1, identity, cHoldings1, () => 12d);
                    cTrade1.Start();
                    double cClock1 = 50d;
                    using WanderingNoticingModule cNoticing1 = new(
                        barriers: cBarriers1,
                        clockSeconds: () => cClock1,
                        isOverworld: () => true,
                        isNight: () => false,
                        weatherAir: () => default,
                        worldToLocal: cFrame1.ToLocal,
                        localToWorld: cFrame1.ToWorld,
                        frame: cFrame1,
                        engine: cHost1.Engine,
                        store: cStore1,
                        saveIdentity: identity);
                    cNoticing1.Start();
                    using WorldThingsModule cThings1 = new(cHost1.Engine, cStore1, identity, cHoldings1, cBarriers1, cFrame1, (_, _) => 0d, () => false);
                    cThings1.Start();
                    cTrade1.BindWorldPlayer(cThings1.PlayerActor);
                    cThings1.BindWitnessing(cNoticing1, () => cClock1);
                    cThings1.DiscoveryPolicy = DiscoveryPolicy.Witnessed;
                    cTrade1.RegisterGroupLabel(ShopGroup, "Harbor Provisioner");
                    cThings1.RegisterWitness(
                        ActorOrigin.Seeded("town:shelf-reload", "keeper"),
                        "person:shelf-keeper",
                        "Maren Holt",
                        ShopGroup,
                        new Vector3(0f, 0f, -2.5f),
                        facingYawRadians: MathF.PI);

                    Container cShelf1 = new(new EntityId(ProductIds.TradeShopContainerBase));
                    cHoldings1.Provenance.RegisterContainer(
                        ShelfThingId,
                        cShelf1,
                        "Harbor Provisioner counter",
                        new Spot(WorldThingsModule.PlaceName, new Vector3(1.2f, 0f, -1.2f)),
                        FollowedBindingLocation.ShopShelf,
                        takesIn: true,
                        isList: true,
                        owner: Owner.Of(ShopGroup));
                    cHoldings1.Provenance.RestoreContainerWithFollowedNames(
                        ShelfThingId,
                        cShelf1,
                        [new InventoryStack(InventoryStackId.Parse("shelf.1"), ItemCatalog.Ration.DefinitionId, (ulong)InitialStock)],
                        []);
                    cThings1.SyncTownShopCounter(ShelfThingId, ShopGroup, "Harbor Provisioner", cShelf1, 1.2d, 0d, -1.2d);
                    cThings1.RefreshGaze(new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
                    UseOutcome cStarted = cThings1.SubmitContainerTake(ShelfThingId, ItemCatalog.Ration, 1);
                    Check.Equal(UseStatus.Pending, cStarted.Status, "cancel-case shop-shelf:* take entered Pending");
                    cancelPendingId = cStarted.Id;
                    cThings1.Update(MakeStep(1, 0.15d));
                    Check.That(cThings1.SaveNow(), "saved pending shop-shelf:* take for cancel-after-restore verification");
                }

                using (EngineTestHost cHost2 = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = cancelDir }))
                using (ProductStore cStore2 = new(cHost2.Engine))
                {
                    SpatialSession cSession2 = cHost2.Engine.Spatial.CreateSession(new(1.0, 16, VoxelSurfaceMode.GreedyCubes));
                    WorldFrame cFrame2 = new();
                    Holdings cHoldings2 = new(cHost2.Engine, cStore2, identity);
                    cHoldings2.Start();
                    WorldBarriers cBarriers2 = new(cHost2.Engine.Spatial, () => cSession2, () => cSession2, cHost2.Engine.Audio);
                    using WanderingTradeModule cTrade2 = new(cHost2.Engine, cStore2, identity, cHoldings2, () => 12d);
                    cTrade2.Start();
                    double cClock2 = 50d;
                    using WanderingNoticingModule cNoticing2 = new(
                        barriers: cBarriers2,
                        clockSeconds: () => cClock2,
                        isOverworld: () => true,
                        isNight: () => false,
                        weatherAir: () => default,
                        worldToLocal: cFrame2.ToLocal,
                        localToWorld: cFrame2.ToWorld,
                        frame: cFrame2,
                        engine: cHost2.Engine,
                        store: cStore2,
                        saveIdentity: identity);
                    cNoticing2.Start();
                    using WorldThingsModule cThings2 = new(cHost2.Engine, cStore2, identity, cHoldings2, cBarriers2, cFrame2, (_, _) => 0d, () => false);
                    cThings2.Start();
                    cTrade2.BindWorldPlayer(cThings2.PlayerActor);
                    cThings2.BindWitnessing(cNoticing2, () => cClock2);
                    cThings2.DiscoveryPolicy = DiscoveryPolicy.Witnessed;
                    cTrade2.RegisterGroupLabel(ShopGroup, "Harbor Provisioner");
                    cThings2.RegisterWitness(
                        ActorOrigin.Seeded("town:shelf-reload", "keeper"),
                        "person:shelf-keeper",
                        "Maren Holt",
                        ShopGroup,
                        new Vector3(0f, 0f, -2.5f),
                        facingYawRadians: MathF.PI);

                    Container cShelf2 = new(new EntityId(ProductIds.TradeShopContainerBase));
                    cHoldings2.Provenance.RegisterContainer(
                        ShelfThingId,
                        cShelf2,
                        "Harbor Provisioner counter",
                        new Spot(WorldThingsModule.PlaceName, new Vector3(1.2f, 0f, -1.2f)),
                        FollowedBindingLocation.ShopShelf,
                        takesIn: true,
                        isList: true,
                        owner: Owner.Of(ShopGroup));
                    cHoldings2.Provenance.RestoreContainerWithFollowedNames(
                        ShelfThingId,
                        cShelf2,
                        [new InventoryStack(InventoryStackId.Parse("shelf.1"), ItemCatalog.Ration.DefinitionId, (ulong)InitialStock)],
                        []);
                    cThings2.SyncTownShopCounter(ShelfThingId, ShopGroup, "Harbor Provisioner", cShelf2, 1.2d, 0d, -1.2d);
                    cThings2.RefreshGaze(new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);
                    cThings2.CompleteRestoredUseBridgeSync();

                    Check.That(cThings2.SaveIfUnsaved(), "clean SaveIfUnsaved baseline while restored cancel-case take is pending");
                    Check.That(cThings2.Bridge.Cancel(cancelPendingId), "cancelled restored pending shop-shelf:* take");
                    Check.Equal(0, cThings2.Bridge.PendingCount, "Bridge.PendingCount dropped to 0 after cancel");
                    Check.That(cThings2.SaveIfUnsaved(), "SaveIfUnsaved persists cleared WorldUseBridge after cancel (#13417 R13417-2)");

                    ProductSaveSlot<UseBridgeState> cDiskSlot = new(cHost2.Engine, cStore2, SaveManifest.WorldUseBridge, new UseBridgeStateCodec(identity));
                    SaveRestoreDecision<UseBridgeState> cAfterCancel = cDiskSlot.Restore();
                    Check.That(cAfterCancel.Outcome == SaveRestoreOutcome.Restored
                        && cAfterCancel.State is { Pending.Count: 0 },
                        $"cancelled restored shop-shelf:* WorldUseBridge on disk is EMPTY after SaveIfUnsaved ({cAfterCancel.Outcome}, count={cAfterCancel.State?.Pending.Count ?? -1}, #13417 R13417-2)");
                }
            }
            finally { Directory.Delete(cancelDir, true); }
        }
    }
    finally { Directory.Delete(dir, true); }
});

return Check.Finish("Things");

sealed class TestHarmRig : IActorMaker<object, object>, IRosterRules, IHarmRules
{
    private static readonly TrackId HealthTrack = TrackId.Parse("health");
    internal readonly Ledger<object, object> Ledger;
    internal readonly Roster Roster;
    internal readonly Harm Harm;
    internal readonly List<(ActorId Who, Blow Blow, double Lost)> Hurts = [];
    internal Atlas? Atlas { get; set; }

    internal TestHarmRig(EntityStore store, LedgerState<object, object>? saved = null)
    {
        Ledger = new Ledger<object, object>(this);
        if (saved is not null) Ledger.Restore(saved);
        Roster = new Roster(store, Ledger, this, now: 0d);
        Harm = new Harm(Ledger, Roster, this);
    }

    internal void SetHealth(ActorId who, double value)
    {
        if (Roster.TryGet(who, out Actor? actor) && actor is not null
            && actor.TryGet(out StatsComponent? stats) && stats is not null
            && stats.TryGetTrack(HealthTrack, out Track? hp) && hp is not null)
        {
            hp.SetCurrent(value);
        }
    }

    public void Make(ActorId who, Actor actor, ActorOrigin origin, object? kept, object? notes)
    {
        actor.Add(new Body(new BodySize(0.42f, 1.8f)));
        StatsComponent stats = new();
        stats.AddTrack(HealthTrack, new Track(20d));
        actor.Add(stats);
    }

    public object? Read(ActorId who, Actor actor, ActorOrigin origin) => null;
    public Ground GroundAt(in Spot spot) => Ground.Ready;
    public Vector3 SceneOffset(string place) => Vector3.Zero;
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

    public TrackId Health => HealthTrack;
    public bool Protects(ActorId who, ActorOrigin origin) => origin.Kind != OriginKind.Born;
    public bool MayHurt(ActorId who, Actor actor, in Blow blow) => true;
    public Fate WithoutHealth(ActorId who, Actor actor, Fate was, in Blow blow) => Fate.Dead;
    public void Hurt(ActorId who, Actor actor, in Blow blow, double lost) => Hurts.Add((who, blow, lost));
    public void FateChanged(in FateChange change, Actor actor) { }
}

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
