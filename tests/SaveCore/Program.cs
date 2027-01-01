using CraftSurvive.Game.Modules.Chemistry;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.Water;
using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Quests;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using CharacterStance = Rusty.Engine.CharacterStance;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Days;
using RustyWorlds.Handling;
using RustyWorlds.Holding;
using RustyWorlds.Hotbars;
using RustyWorlds.Living;
using RustyWorlds.Moving;
using RustyWorlds.Noticing;
using RustyWorlds.Places;
using RustyWorlds.Playing;
using RustyWorlds.Questing;
using RustyWorlds.Roads;
using RustyWorlds.Saving;
using RustyWorlds.Time;
using RustyWorlds.Trading;
using WorldsTravelState = RustyWorlds.Roads.TravelState;
using WorldsTravelStop = RustyWorlds.Roads.TravelStop;
using TravelStop = CraftSurvive.Game.Modules.Travel.TravelStop;

const ulong Seed = 0x5EED_CAFE_F00DUL;
const int MaximumHealth = 20;
SaveIdentity identity = new(TerrainGeneratorContract.CurrentVersion, Seed);
// --- one sample of every saved state, each through its own codec ----------------------------------
TerrainOverlaySnapshot overlay = new(Seed,
[
    new TerrainOverlayEntry(new VoxelAddress(-3, 4, 5), TerrainConstants.EmptyMaterial),
    new TerrainOverlayEntry(new VoxelAddress(2, 7, -1), TerrainConstants.StoneMaterial),
]);
DiscoverySnapshot journal = new(Seed,
[
    new DiscoveryEntry(1, -2, PoiKind.Ruin, 256, -512, DiscoveryStage.Seen, 10, 20),
    new DiscoveryEntry(3, 4, PoiKind.CaveMouth, 768, 1024, DiscoveryStage.Visited, 30, 40),
]);
BlockEntityIndex index = new();
index.Place(BlockEntityKind.Light, new VoxelAddress(9, 9, 9), 1);
index.Place(BlockEntityKind.Door, new VoxelAddress(-4, 12, 7), 1);
index.Place(BlockEntityKind.Container, new VoxelAddress(-4, 12, 8), 5);
BlockEntityRecord[] entities = index.Snapshot();
PlayerContinuation player = new(812.5, 14.0, -96.25, 1.25, -0.3, 17, 2, 350, 6,
    CharacterStance.Crouched, StandWaits: true,
    HasLastSound: true, LastSoundX: 810.25, LastSoundY: 14.0, LastSoundZ: -95.5,
    LastSoundYaw: 0.75f, LastSoundStance: CharacterStance.Standing, RecoveryHeld: true,
    WaterState: WaterState.Submerged, WaterCurrentExposure: 2.25f, AirwaysSubmerged: true, WaterSwimming: true);
WorldConditionsState conditions = new(12, 0.8125, Difficulty.Harsh);
SurvivalState tracks = SurvivalState.Fresh with { Satiety = 61.25, Breath = 7.5, Wetness = 0.4, Chill = 0.15 };
EquippedItem[] wornGear =
[
    new EquippedItem(EquipmentSlot.Head, ItemCatalog.Hat),
    new EquippedItem(EquipmentSlot.Body, ItemCatalog.Coat),
    new EquippedItem(EquipmentSlot.MainHand, ItemCatalog.Blade),
    new EquippedItem(EquipmentSlot.OffHand, ItemCatalog.Buckler),
];
CarriedItems carried = new([new SlotContents(0, ItemCatalog.Torch, 4), new SlotContents(3, ItemCatalog.Meat, 3), new SlotContents(20, ItemCatalog.Oil, 1)], wornGear,
    [new ItemCount(ItemCatalog.Meat, 130), new ItemCount(ItemCatalog.Ration, 12), new ItemCount(ItemCatalog.Coat, 2)], tracks);

HomeMarker homeMarker = new(-1234.5, 2048.25);
SledSave sledSave = new(512.75, -96.5);

WorldMapSave mapSave = new(3, WorldMapGenerator.Generate(new TerrainConfiguration(Seed, 4096)));

BuildPieceSet built = new();
built.Add(new PlacedPiece(PieceKind.Floor, PieceMaterial.Planks, 1488, 314, -952, 0));
built.Add(new PlacedPiece(PieceKind.Doorway, PieceMaterial.Masonry, 1484, 315, -944, 2));
built.Add(new PlacedPiece(PieceKind.Roof, PieceMaterial.Shingles, -4, 325, 8, 1));
PlacedPiece[] pieces = built.Snapshot();
PieceRemnant[] broken =
[
    new(new PlacedPiece(PieceKind.Wall, PieceMaterial.Masonry, -40, 300, 16, 1), [new Crater(new Vector3(-10f, 76f, 4.5f), 1.25f)]),
    new(new PlacedPiece(PieceKind.Floor, PieceMaterial.Planks, 8, 300, 8, 0),
        [new Crater(new Vector3(2.5f, 75f, 2f), 1f), new Crater(new Vector3(1.5f, 75f, 2.5f), 0.75f)]),
];

// Everyone something can have happened to, with every part an entry can have: a hurt animal, a dead one whose body still lies
// there, someone down, someone travelling with another, and one made on the spot; a herd that has lost two and got one back.
ActorOrigin guide = ActorOrigin.Named("port-lee-reckoner-chief");
LedgerEntry<ActorChanges, string> Entry(ulong id, ActorOrigin origin) => new(new ActorId(id), origin);
LedgerState<ActorChanges, string> actors = new(3,
[
    Entry(4, ActorOrigin.Born("mammoth@3,-7#1", 9)) with
    {
        Kept = new ActorChanges(21, Mind: new MindSave(
            0xA1B2C3D4u,
            "flee",
            1.25d,
            0.15d,
            [0.08d],
            Courage: new CourageSave(
                Heart: 2,
                ForSeconds: 1.75d,
                Sum: 36.5f,
                Broke: 1,
                FightsOn: false,
                SafeSeconds: 3.25d,
                Seen: [2, 1, 0],
                Coming: [new SavedLossToCome(0, 0.22d), new SavedLossToCome(1, 0.41d)],
                LookInSeconds: 0.35d,
                KnownLostActors: [101UL, 102UL],
                PendingLostActors: [new SavedPendingPackLoss(103UL, 0.22d), new SavedPendingPackLoss(104UL, 0.41d)],
                FearCauses: [new SavedFearCause("any", "struck by defending mammoth", 5400.25d, 18.0d, 22.0d)],
                FleeFromX: -810.5f,
                FleeFromZ: 4092.25f))),
        WorkedOut = 5400.25,
    },
    Entry(5, ActorOrigin.Born("mammoth@3,-7#1", 2)) with { Fate = Fate.Dead, FateSince = 5400.5, Kept = new ActorChanges(0),
        Where = Whereabouts.At(new Spot("land", new Vector3(-812.5f, 63.75f, 4096), new Quaternion(0, 0.6f, 0, 0.8f))) },
    Entry(6, ActorOrigin.Born("brood-vessel@cave:12,0/ruin#3", 0)) with { Kept = new ActorChanges(null, new UsedUp(3, 5399.75)) },
    Entry(7, ActorOrigin.Born("brood-bearer@cave:12,0/ruin#4", 0)) with { Kept = new ActorChanges(12, new UsedUp(1, 0), Mind: new MindSave(0x13579BDFu, "flank", 0.75d, 0.22d, [0.12d, 0.24d], "fight rival", 2.5d, 0.18d)), Notes = "met" },
    Entry(0x8000_0000_0000_0001UL, ActorOrigin.Seeded("town:Port Lee", "0,1/house-north/0")) with { Fate = Fate.Down, FateSince = 100, HereUntil = 90, StoodSince = 80.5, Kept = new ActorChanges(0, AfraidUntil: 150.25),
        Grudges = [new Grudge(new ActorId(77), Attitude.Hostile), new Grudge(new ActorId(78), Attitude.Friendly)], Notes = "met at the quay" },
    Entry(0x8000_0000_0000_0002UL, guide) with { Protected = true, Where = Whereabouts.InCompanyOf(new ActorId(0x8000_0000_0000_0001UL)) },
    Entry(ulong.MaxValue, ActorOrigin.Made("brood-skitterer", "land", 41)) with { Protected = false, Where = Whereabouts.Nowhere("on a map") },
])
{
    Herds = [new HerdEntry("hipparion@-1,-1#0", 0, 0, [], null), new HerdEntry("mammoth@3,-7#1", 10, 11, [0, 1, 3, 4, 5, 6, 7, 8, 10], 5400.5) { LastBorn = 5400.5 }],
};
bool SameActors(LedgerState<ActorChanges, string> left, LedgerState<ActorChanges, string> right) => left.Made == right.Made
    && left.Entries.Select(entry => entry with { Grudges = [] }).SequenceEqual(right.Entries.Select(entry => entry with { Grudges = [] }))
    && left.Entries.Zip(right.Entries).All(pair => pair.First.Grudges.SequenceEqual(pair.Second.Grudges))
    && left.Herds.Select(herd => herd with { Members = [] }).SequenceEqual(right.Herds.Select(herd => herd with { Members = [] }))
    && left.Herds.Zip(right.Herds).All(pair => pair.First.Members.SequenceEqual(pair.Second.Members));

SavedForm[] forms =
[
    SavedForm.For(SaveManifest.WorldMap, new WorldMapCodec(), mapSave, MapFields.FieldCount * sizeof(float),
        (left, right) => left.Generation == right.Generation && left.Map.Fingerprint == right.Map.Fingerprint
            && left.Map.Fields.Elevation.SequenceEqual(right.Map.Fields.Elevation)
            && left.Map.Fields.Discharge.SequenceEqual(right.Map.Fields.Discharge)
            && left.Map.Fields.Sinks.SequenceEqual(right.Map.Fields.Sinks)
            && left.Map.Rivers.Reaches.Count == right.Map.Rivers.Reaches.Count, null),
    SavedForm.For(SaveManifest.TerrainOverlay, new TerrainOverlayCodec(identity), overlay, TerrainOverlayCodec.RecordBytes,
        (left, right) => left.Entries.SequenceEqual(right.Entries), seed => new TerrainOverlayCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.DiscoveryJournal, new DiscoveryCodec(identity), journal, DiscoveryCodec.RecordBytes,
        (left, right) => left.Entries.SequenceEqual(right.Entries), seed => new DiscoveryCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.BlockEntities, new BlockEntityCodec(identity), entities, BlockEntityCodec.RecordBytes,
        (left, right) => left.SequenceEqual(right), seed => new BlockEntityCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.BuildPieces, new BuildPieceCodec(identity), pieces, BuildPieceCodec.RecordBytes,
        (left, right) => left.SequenceEqual(right), seed => new BuildPieceCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.BuildRemnants, new RemnantCodec(identity), broken, RemnantCodec.RecordBytes,
        (left, right) => left.Length == right.Length && left.Zip(right).All(pair => pair.First.Piece == pair.Second.Piece && pair.First.Craters.SequenceEqual(pair.Second.Craters)),
        seed => new RemnantCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.PlayerContinuation, new PlayerContinuationCodec(identity, MaximumHealth), player, PlayerContinuationCodec.RecordBytes,
        (left, right) => left == right, seed => new PlayerContinuationCodec(identity with { Seed = seed }, MaximumHealth)),
    SavedForm.For(SaveManifest.WorldConditions, new WorldConditionsCodec(identity), conditions, WorldConditionsCodec.RecordBytes,
        (left, right) => left == right, seed => new WorldConditionsCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.PlayerInventory, new InventoryCodec(identity), carried, InventoryCodec.RecordBytes,
        (left, right) => left.Slots.SequenceEqual(right.Slots) && left.Worn.SequenceEqual(right.Worn) && left.Sled.SequenceEqual(right.Sled) && left.Survival == right.Survival,
        seed => new InventoryCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.PlayerHotbar, new HotbarCodec(identity),
        new HotbarState(
        [
            new Asked("formula", To: "composed"),
            new Asked("use-item", To: "bandage"),
            new Asked("use-slot", Much: 10),
            null,
            new Asked("rest"),
            new Asked("technique", To: "steady"),
            null,
            null,
            new Asked("place-torch"),
        ], Chosen: 3),
        HotbarCodec.RecordBytes,
        (left, right) => left.Chosen == right.Chosen && left.Places.SequenceEqual(right.Places),
        seed => new HotbarCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.PlayerPackUseHold, new PackUseHoldCodec(identity), 3.5f, PackUseHoldCodec.RecordBytes,
        (left, right) => MathF.Abs(left - right) < 1e-6f,
        seed => new PackUseHoldCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.TravelHome, new HomeMarkerCodec(identity), homeMarker, HomeMarkerCodec.RecordBytes,
        (left, right) => left == right, seed => new HomeMarkerCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.TravelSled, new SledCodec(identity), sledSave, SledCodec.RecordBytes,
        (left, right) => left == right, seed => new SledCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.TravelBoat, new BoatCodec(identity), new BoatSave(CraftSurvive.Game.Modules.Travel.BoatKind.Canoe, -1200.5, 3400.25, 1.25), BoatCodec.RecordBytes,
        (left, right) => left == right, seed => new BoatCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.TravelEncounter, new TravelEncounterCodec(identity), new TravelEncounter(Asked: true, TravelWater.Lake, Hunters: 0, new TravelStop(new(-1200.5f, 340.25f), Afloat: true, Sled: true)), TravelEncounterCodec.RecordBytes,
        (left, right) => left == right, seed => new TravelEncounterCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.WaterStage, new RiverStageCodec(identity),
        new RiverStageState(2884, [12.5, 0, 3e6], [0, 1250.5, 3], [0.25, 0], [1.5, 0.75]), RiverStageCodec.RecordBytes,
        (left, right) => left.Hours == right.Hours && left.Storage.SequenceEqual(right.Storage) && left.Frost.SequenceEqual(right.Frost)
            && left.Snow.SequenceEqual(right.Snow) && left.Ground.SequenceEqual(right.Ground),
        seed => new RiverStageCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.WeatherSnow, new SnowCoverCodec(identity),
        (IReadOnlyList<SnowCell>)[new SnowCell(-3, -1, 0.25, 610.5), new SnowCell(4, -1, 0, 611), new SnowCell(-2, 7, 0.8, 2.25)], SnowCoverCodec.RecordBytes,
        (left, right) => left.SequenceEqual(right), seed => new SnowCoverCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.ChemistryScars, new BurnScarsCodec(identity),
        (IReadOnlyList<ScarColumn>)[new ScarColumn(-6779, 2028, 9250.5), new ScarColumn(1187, 2028, 9251), new ScarColumn(-2, 8187, 12)], BurnScarsCodec.RecordBytes,
        (left, right) => left.SequenceEqual(right), seed => new BurnScarsCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.TownDevelopment, new TownDevelopmentCodec(identity),
        (IReadOnlyList<StoredSwap>)[new StoredSwap(0x1234_5678_9ABC_DEF0UL, 0, 1, 77, 90, false, 3), new StoredSwap(0x1234_5678_9ABC_DEF0UL, 2, 0, 0xFFFF_0000_0000_0001UL, 270, true, 41),
            new StoredSwap(0xF000_0000_0000_0002UL, 1, 1, 5, 0, false, 0)], TownDevelopmentCodec.RecordBytes,
        (left, right) => left.SequenceEqual(right), seed => new TownDevelopmentCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.ActorLedger, new ActorLedgerCodec(identity), actors, ActorLedgerCodec.RecordBytes, SameActors,
        seed => new ActorLedgerCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.PowderSmoke, new PowderSmokeCodec(identity),
        (IReadOnlyList<SavedPowderCloud>)
        [
            new SavedPowderCloud(-1240.5, 64.25, 318.75, 19.8f, new Vector3(1.2f, 0.8f, 1.4f), new Vector3(0.05f, -0.02f, 0.01f), new Vector3(0f, 0f, -1f), 4.5f, 1.25f, 62.5, 0.18f),
            new SavedPowderCloud(2048.125, 81.5, -512.0, 200.0f, new Vector3(3.5f, 2.2f, 3.5f), Vector3.Zero, Vector3.Zero, 0f, 12.5f, 80.0, 0.05f),
        ],
        PowderSmokeCodec.RecordBytes,
        (left, right) => left.SequenceEqual(right),
        seed => new PowderSmokeCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.FirearmArmory, new FirearmArmoryCodec(identity),
        new FirearmArmorySnapshot(
            ReserveFlintlockBall: 19,
            ReservePercussionBall: 25,
            ReserveRevolverBall: 30,
            ReserveScatterShot: 14,
            ActiveReloadWeaponCode: FirearmSpecs.Get(WeaponCatalog.FlintlockMusketId).Code,
            Firearms:
            [
                new SavedFirearmState(FirearmSpecs.Get(WeaponCatalog.FlintlockMusketId).Code, 0, 0, false, true, false,
                    new FirearmReloadWork(WeaponCatalog.FlintlockMusketId, 5.40f, 2.35d, 1, 1, false, UnitsReady: 0)),
                new SavedFirearmState(FirearmSpecs.Get(WeaponCatalog.CoachGunId).Code, 1, 0, true, false, false,
                    new FirearmReloadWork(WeaponCatalog.CoachGunId, 5.80f, 3.65d, 2, 2, false, UnitsReady: 1)),
                new SavedFirearmState(FirearmSpecs.Get(WeaponCatalog.DragoonRevolverId).Code, 4, 2, false, false, true, null),
            ]),
        FirearmArmoryCodec.RecordBytes,
        (left, right) => left.ReserveFlintlockBall == right.ReserveFlintlockBall
            && left.ReservePercussionBall == right.ReservePercussionBall
            && left.ReserveRevolverBall == right.ReserveRevolverBall
            && left.ReserveScatterShot == right.ReserveScatterShot
            && left.ActiveReloadWeaponCode == right.ActiveReloadWeaponCode
            && left.Firearms.SequenceEqual(right.Firearms),
        seed => new FirearmArmoryCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.WorldThings, new WorldThingsCodec(identity),
        new WorldThingsSnapshot(
            NextBagSequence: 14,
            Doors:
            [
                new SavedDoorState("door:block:-4,12,7", true),
                new SavedDoorState("door:piece:10,64,-8,1", false),
                new SavedDoorState("door:tower:3", true),
            ],
            Containers:
            [
                new SavedContainerThing("bag:11", WorldContainerKind.GroundBag, -1240.5, 64.25, 318.75, 0.75f, true,
                    [new SavedWorldItem(ItemCatalog.Bandage.Code, 2), new SavedWorldItem(ItemCatalog.Torch.Code, 4)]),
                new SavedContainerThing("cache:poi:12,-9", WorldContainerKind.PoiCache, 512.0, 70.0, -384.0, 0f, true,
                    [new SavedWorldItem(ItemCatalog.Ration.Code, 3)]),
                new SavedContainerThing("cache:tower:3", WorldContainerKind.TowerCache, 96.5, 42.0, 224.25, 1.57f, true, []),
                new SavedContainerThing("crate:dock-1", WorldContainerKind.SupplyCrate, 12.25, 64.0, -18.5, 0.5f, true,
                    [new SavedWorldItem(ItemCatalog.Ration.Code, 2)], OwnerGroup: "town:Port Lee/provisioner"),
                new SavedContainerThing("crate:heavy-1", WorldContainerKind.HeavyCrate, 16.0, 64.0, -19.0, 0f, true, []),
                new SavedContainerThing("loose:bench-1", WorldContainerKind.LooseGoods, 25.5, 64.5, -13.0, 0f, true,
                    [new SavedWorldItem(ItemCatalog.Ration.Code, 1)], OwnerGroup: "town:Port Lee/inn"),
                new SavedContainerThing("stall:port-1", WorldContainerKind.MarketStall, 22.0, 64.0, -14.0, 0.25f, true,
                    [new SavedWorldItem(ItemCatalog.Ration.Code, 4), new SavedWorldItem(ItemCatalog.Bandage.Code, 2)], OwnerGroup: "town:Port Lee/provisioner"),
            ],
            CarriedOff:
            [
                "1:crate:dock-1",
                "42:crate:inn-2",
            ],
            SeededTowns:
            [
                "hamlet:Arroyo Hondo",
                "town:Port Lee",
            ]),
        WorldThingsCodec.RecordBytes,
        (left, right) => left.NextBagSequence == right.NextBagSequence
            && left.Doors.SequenceEqual(right.Doors)
            && (left.CarriedOff ?? []).SequenceEqual(right.CarriedOff ?? [])
            && (left.SeededTowns ?? []).SequenceEqual(right.SeededTowns ?? [])
            && left.Containers.Count == right.Containers.Count
            && left.Containers.Zip(right.Containers).All(pair =>
                pair.First.Id == pair.Second.Id
                && pair.First.Kind == pair.Second.Kind
                && pair.First.WorldX == pair.Second.WorldX
                && pair.First.WorldY == pair.Second.WorldY
                && pair.First.WorldZ == pair.Second.WorldZ
                && pair.First.YawRadians == pair.Second.YawRadians
                && pair.First.Opened == pair.Second.Opened
                && pair.First.PendingSettle == pair.Second.PendingSettle
                && pair.First.OwnerGroup == pair.Second.OwnerGroup
                && pair.First.Items.SequenceEqual(pair.Second.Items)),
        seed => new WorldThingsCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.WorldUseBridge, new UseBridgeStateCodec(identity),
        new UseBridgeState(
            NextId: 5L,
            Pending:
            [
                new PendingUseState(
                    Id: 5L,
                    Who: new ActorId(1UL),
                    Thing: "stall:harbour",
                    Verb: "take",
                    Words: "Steal (Port Provisioner)",
                    Minded: true,
                    Into: 0.25f,
                    Takes: 0.5f,
                    Where: new Vector3(1.5f, 0.8f, -2.25f),
                    Everything: false,
                    Item: "ration",
                    Many: 4UL,
                    Onto: 3,
                    Worn: null,
                    Stack: "stack.1",
                    IsUnique: false,
                    FromOwnPack: false,
                    LotIndex: 0,
                    SameKindCount: 1),
                new PendingUseState(
                    Id: 4L,
                    Who: new ActorId(2UL),
                    Thing: "crate:inn",
                    Verb: "take",
                    Words: "Steal all (The Gull's Rest)",
                    Minded: true,
                    Into: 0.1f,
                    Takes: 0.5f,
                    Where: new Vector3(-4.0f, 1.0f, 6.5f),
                    Everything: true),
            ]),
        UseBridgeStateCodec.RecordBytes,
        (left, right) => left.NextId == right.NextId && left.Pending.SequenceEqual(right.Pending),
        seed => new UseBridgeStateCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.WorldCarrying, new CarryStateCodec(identity),
        new CarryState(
            NextImpactId: 7UL,
            Objects:
            [
                new CarriedObjectState(
                    Id: "crate:airborne",
                    Spot: new Spot("overworld", new Vector3(14.5f, 66.25f, -12.75f), 0.4f),
                    Rotation: Quaternion.Normalize(new Quaternion(0.1f, 0.6f, -0.2f, 0.76f)),
                    Phase: CarryPhase.Airborne,
                    Carrier: null,
                    OccupiedHands: Hands.None,
                    LinearVelocity: new Vector3(2.5f, 1.25f, -5.5f),
                    AngularVelocity: new Vector3(0.5f, -1.2f, 0.25f),
                    SupportId: null,
                    LastSafeSpot: new Spot("overworld", new Vector3(12.0f, 64.0f, -10.0f), 0.4f),
                    ThrownBy: new ActorId(1UL),
                    LiftedFrom: null,
                    ImpactCooldown: 0.125f,
                    LastImpactTarget: "actor:42",
                    ThrowGrace: 0.08f),
                new CarriedObjectState(
                    Id: "crate:held",
                    Spot: new Spot("overworld", new Vector3(10.0f, 65.1f, -9.25f), 1.1f),
                    Rotation: Quaternion.Identity,
                    Phase: CarryPhase.Held,
                    Carrier: new ActorId(1UL),
                    OccupiedHands: Hands.Both,
                    LinearVelocity: Vector3.Zero,
                    AngularVelocity: Vector3.Zero,
                    SupportId: null,
                    LastSafeSpot: new Spot("overworld", new Vector3(10.0f, 64.0f, -8.0f), 1.1f),
                    ThrownBy: null,
                    LiftedFrom: new Spot("overworld", new Vector3(8.5f, 64.0f, -6.0f), 0.0f),
                    ImpactCooldown: 0f,
                    LastImpactTarget: null,
                    ThrowGrace: 0f),
                new CarriedObjectState(
                    Id: "crate:settled",
                    Spot: new Spot("overworld", new Vector3(12.0f, 64.0f, -10.0f), 0f),
                    Rotation: Quaternion.Identity,
                    Phase: CarryPhase.Settled,
                    Carrier: null,
                    OccupiedHands: Hands.None,
                    LinearVelocity: Vector3.Zero,
                    AngularVelocity: Vector3.Zero,
                    SupportId: null,
                    LastSafeSpot: new Spot("overworld", new Vector3(12.0f, 64.0f, -10.0f), 0f),
                    ThrownBy: null,
                    LiftedFrom: null,
                    ImpactCooldown: 0f,
                    LastImpactTarget: null,
                    ThrowGrace: 0f),
                new CarriedObjectState(
                    Id: "keg:settling",
                    Spot: new Spot("overworld", new Vector3(12.0f, 64.65f, -10.0f), -0.5f),
                    Rotation: Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.5f),
                    Phase: CarryPhase.Settling,
                    Carrier: null,
                    OccupiedHands: Hands.None,
                    LinearVelocity: new Vector3(0f, -0.35f, 0f),
                    AngularVelocity: Vector3.Zero,
                    SupportId: "crate:settled",
                    LastSafeSpot: new Spot("overworld", new Vector3(12.0f, 64.65f, -10.0f), -0.5f),
                    ThrownBy: null,
                    LiftedFrom: null,
                    ImpactCooldown: 0f,
                    LastImpactTarget: null,
                    ThrowGrace: 0f),
            ]),
        CarryStateCodec.RecordBytes,
        (left, right) => left.NextImpactId == right.NextImpactId
            && left.Objects.SequenceEqual(right.Objects),
        seed => new CarryStateCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.TownTrade, new TradeStateCodec(identity),
        new TradeSaveSnapshot(
            PurseCrowns: 2UL,
            PurseSilvers: 4UL,
            PurseCoppers: 7UL,
            PackMarks:
            [
                new SavedPackMark(3, "town:Port Lee/provisioner", Leave.No),
                new SavedPackMark(14, "town:Brackwater/goods", Leave.Found),
            ],
            Shops:
            [
                new SavedShopState("town:Brackwater/goods", 1UL, 3UL, 8UL,
                    [new SavedShopItem(ItemCatalog.Bandage.Code, 6), new SavedShopItem(ItemCatalog.Torch.Code, 9)]),
                new SavedShopState("town:Port Lee/provisioner", 2UL, 5UL, 4UL,
                    [new SavedShopItem(ItemCatalog.Claw.Code, 2), new SavedShopItem(ItemCatalog.Ration.Code, 10)]),
            ],
            Flows:
            [
                new FlowState("restock:town:Brackwater/goods", 30.0d, null),
                new FlowState("restock:town:Port Lee/provisioner", 54.0d, 78.0d),
            ],
            WornMarks:
            [
                new SavedWornMark(EquipmentSlot.Head, "town:Brackwater/goods", Leave.No),
            ],
            SledMarks:
            [
                new SavedSledMark(ItemCatalog.Bandage.Code, 2, "town:Port Lee/goods", Leave.No),
            ]),
        TradeStateCodec.RecordBytes,
        (left, right) => left.PurseCrowns == right.PurseCrowns
            && left.PurseSilvers == right.PurseSilvers
            && left.PurseCoppers == right.PurseCoppers
            && left.PackMarks.SequenceEqual(right.PackMarks)
            && (left.WornMarks ?? []).SequenceEqual(right.WornMarks ?? [])
            && (left.SledMarks ?? []).SequenceEqual(right.SledMarks ?? [])
            && left.Flows.SequenceEqual(right.Flows)
            && left.Shops.Count == right.Shops.Count
            && left.Shops.Zip(right.Shops).All(pair =>
                pair.First.ShopKey == pair.Second.ShopKey
                && pair.First.TillCrowns == pair.Second.TillCrowns
                && pair.First.TillSilvers == pair.Second.TillSilvers
                && pair.First.TillCoppers == pair.Second.TillCoppers
                && pair.First.Stock.SequenceEqual(pair.Second.Stock)),
        seed => new TradeStateCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.WorldNoticing, new NoticingStateCodec(identity),
        new NoticingSaveData(
            Knowledge: new KnowledgeState(4,
            [
                new Knows("person:abcd1234",
                [
                    new Learned(
                        new Account("shot:1", "shot")
                        {
                            Number = 1,
                            Began = "person:abcd1234",
                            Happening = 1,
                            By = "player",
                            At = 1234.5,
                            Where = new Spot("land", new Vector3(12.5f, 10f, -4.25f)),
                            Within = 18f,
                            Sure = Sure.Certain,
                        },
                        How.Heard,
                        1235.0) { Fresh = 1235.0 },
                    new Learned(
                        new Account("side:player", "deed:town/Port Lee/provisioner:tried to steal")
                        {
                            Number = 2,
                            Began = "person:abcd1234",
                            Happening = 2,
                            By = "player",
                            At = 1236.0,
                            Where = new Spot("overworld", new Vector3(22.0f, 64.0f, -14.0f)),
                            Sure = Sure.Certain,
                        },
                        How.Saw,
                        1236.0) { Fresh = 1236.0 },
                ]),
            ]),
            Traces: new TracesState(2,
            [
                new Trace(1, "missing-goods", 1200.0, new Spot("land", new Vector3(4f, 10f, 8f))) { Happening = 2, On = "shop:town:Port Lee/provisioner" },
            ]),
            Noticers:
            [
                new Noticer("person:abcd1234", 42, [],
                [
                    new Dawns("player", new Account("blow:3", "struck") { Happening = 3, At = 1240.0, Sure = Sure.Fairly }, How.Heard, 1240.5),
                ]),
            ],
            NextHappening: 5),
        1,
        (left, right) => left.NextHappening == right.NextHappening
            && left.Knowledge.Count == right.Knowledge.Count
            && left.Knowledge.Holders.Count == right.Knowledge.Holders.Count
            && left.Knowledge.Holders[0].Holder == right.Knowledge.Holders[0].Holder
            && left.Knowledge.Holders[0].Learned.SequenceEqual(right.Knowledge.Holders[0].Learned)
            && left.Traces.Count == right.Traces.Count
            && left.Traces.Each.SequenceEqual(right.Traces.Each)
            && left.Noticers.Count == right.Noticers.Count
            && left.Noticers[0].Who == right.Noticers[0].Who
            && left.Noticers[0].Looked == right.Noticers[0].Looked
            && left.Noticers[0].Dawns.SequenceEqual(right.Noticers[0].Dawns),
        seed => new NoticingStateCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.CombatFighting, new FightingStateCodec(identity),
        new FightingSaveSnapshot(
            Strikes: new StrikesState(
                NextDeed: 14UL,
                UnderWay:
                [
                    new UnderWayState(new ActorId(1UL))
                    {
                        Hand = "right",
                        Attack = WeaponCatalog.CutlassId,
                        Deed = 12UL,
                        Starts = 0.9f,
                        Is = DoingIs.Committed,
                        IsHeld = false,
                        Times = new BlowTimes(0.18f, 0.14f, 0.30f) { Holds = 0.05f, Commits = 0.14f },
                        Before = 0.04f,
                        Into = 0.12f,
                        Start = 0.0f,
                        Opens = 0.45f,
                        Commits = true,
                        Committed = 0.14f,
                        At = new ActorId(77UL),
                        Aim = new Vector3(0f, 0f, -1f),
                        IsAimed = true,
                        Loosed = false,
                        IsOver = false,
                        IsRelease = false,
                        Spot = new Spot("land", new Vector3(10f, 2f, -4f), Quaternion.Identity),
                        Settled = Spared.No,
                        AimedOn = 0.02f,
                        Longer = 0.08f,
                        Kept = 0f,
                        HasLetGo = false,
                        Count = 5u,
                        Struck = [new ActorId(77UL)],
                        Broken = [9001UL],
                        Making = new HeldState("spark", 13UL, new ActorId(77UL), new Vector3(0f, 0f, -1f), 0.25f, false, false, 0.85f, "left"),
                        Ready = new HeldState("ward", 11UL, null, null, 0.6f, false, false, 0.8f, "left"),
                        Up = new UpheldState(new ActorId(77UL), 0.5f, 2, new Vector3(0f, 0f, -1f), 6.5f, [new UpheldMet(new ActorId(77UL), 9.5d)], [new ActorId(88UL)]) { Turn = 2 },
                        Lunge = new LungeState("land", true, new Vector3(9f, 2f, -3f), 1.4f, 0.2d, 0.35f, 0.5f, [new ActorId(77UL)]),
                    },
                ],
                Shots:
                [
                    new ShotState(new ActorId(1UL), "throw-charge", 10UL, "land", new Vector3(10f, 3.5f, -5f), new Vector3(0f, 0.1f, -1f), 3.2f, 1.0f, new ActorId(77UL), 0.1f, 1, [9002UL], Spared.No),
                ]),
            LitCharges:
            [
                new LitState("powder-keg", "land", new Vector3(12f, 2.35f, -8f), Vector3.Zero, Quaternion.Identity, 0.14f, new ActorId(1UL), null,
                    new Breakable(9001UL, new Vector3(11.65f, 2f, -8.35f), new Vector3(12.35f, 2.75f, -7.65f)), Deed: 10UL),
            ],
            PlacedCharges:
            [
                new SavedPlacedCharge(9001UL, "land", new Vector3(12f, 2f, -8f), 2, "powder-keg", Ignited: true),
                new SavedPlacedCharge(9002UL, "land", new Vector3(14f, 2f, -8f), 2, "powder-keg", Ignited: false),
            ],
            NextPlacedChargeOrdinal: 2UL,
            PlayerDoing: new DoingState
            {
                Is = DoingIs.Recovery,
                Into = 0.08f,
                Lasts = 0.30f,
                IsOpen = false,
                Push = new Vector3(0.4f, 0f, 0f),
                PushLasts = 0.12f,
                PushWhole = new Vector3(0.8f, 0f, 0f),
                PushTakes = 0.25f,
                Goes = new Vector3(0.05f, 0f, 0f),
                Fallen = null,
                SinceFlinch = 1.5f,
                Count = 5u,
                Rise = 0.1f,
                Longer = 0.02f,
                Blow = new BlowState(new BlowTimes(0.18f, 0.14f, 0.30f), 0f, 0.18f, true, false, false, 0f, false, DoingIs.Recovery, 0.08f, Hands.Right),
                Left = new BlowState(new BlowTimes(0.12f, 0.10f, 0.20f), 0f, 0.12f, false, false, false, 0f, true, DoingIs.Warning, 0.04f, Hands.Left),
            },
            PlayerGuard: new GuardState(GuardIs.Up, 0.25f, 1.0f, 0.12f, 0.4f, 0.25f, 1.2f, 0.15f, false, true, false, true),
            GuardBreath: 78.5f,
            ActiveSwingWeaponId: WeaponCatalog.CutlassId,
            ActiveSwingAim: new Vector3(0f, 0f, -1f),
            ActiveSwingIsThrow: false,
            ActiveThrowSpeed: 11.5f,
            StrikesOwnsActiveSwing: true,
            ActiveSwingTarget: new ActorId(77UL),
            ActiveSwingReachOverride: 3.2f,
            SwingCount: 7,
            HitAnyThisSwing: true,
            ActorDoings:
            [
                new SavedActorDoing(new ActorId(77UL), new DoingState { Is = DoingIs.Stagger, Into = 0.2f, Lasts = 0.85f, Fallen = 1.75f, SinceFlinch = 0.2f, Count = 2u }),
            ],
            StrikesPlayerPressure: new PressureState(0.9f, [new ThreatOf(new ActorId(77UL), new ThreatState { SinceKnown = 0.3f, HasShot = true, WantsTurn = true, Waited = 1.25f, SinceAsked = 0.05f })]),
            PlayerPressureLeft: 0.75f,
            ActorThreats: [new ThreatOf(new ActorId(77UL), new ThreatState { SinceKnown = 0.3f, HasShot = false, WantsTurn = true, Waited = 0.6f, SinceAsked = 0.02f })],
            ActorOrigins:
            [
                new SavedActorOrigin(new ActorId(1UL), ActorOrigin.Named("player")),
                new SavedActorOrigin(new ActorId(77UL), ActorOrigin.Born("gaunt@save-core", 0)),
            ],
            PlayerHands: new HeldHandsState(
                Right: new HeldHandState(
                    Requested: WeaponCatalog.PercussionRifleId,
                    Shown: WeaponCatalog.CutlassId,
                    Phase: HeldPhase.Regripping,
                    Lowered: 0.45f,
                    RegripLeft: 0.08f,
                    RegripTotal: 0.14f,
                    Stowed: false,
                    WorkNeeds: Hands.Both,
                    WorkDelay: 0.25f,
                    WorkRegrip: 0.14f),
                Left: new HeldHandState(
                    Requested: "lantern",
                    Shown: "lantern",
                    Phase: HeldPhase.Stowed,
                    Lowered: 1f,
                    RegripLeft: 0f,
                    RegripTotal: 0f,
                    Stowed: false,
                    WorkNeeds: Hands.None,
                    WorkDelay: 0f,
                    WorkRegrip: 0f))),
        1,
        (left, right) => left.Strikes.NextDeed == right.Strikes.NextDeed
            && left.Strikes.UnderWay.Count == right.Strikes.UnderWay.Count
            && left.Strikes.UnderWay[0].Who == right.Strikes.UnderWay[0].Who
            && left.Strikes.UnderWay[0].Hand == right.Strikes.UnderWay[0].Hand
            && left.Strikes.UnderWay[0].Attack == right.Strikes.UnderWay[0].Attack
            && left.Strikes.UnderWay[0].Deed == right.Strikes.UnderWay[0].Deed
            && left.Strikes.UnderWay[0].Starts == right.Strikes.UnderWay[0].Starts
            && left.Strikes.UnderWay[0].Making == right.Strikes.UnderWay[0].Making
            && left.Strikes.UnderWay[0].Ready == right.Strikes.UnderWay[0].Ready
            && left.Strikes.UnderWay[0].Up!.Beats == right.Strikes.UnderWay[0].Up!.Beats
            && left.Strikes.UnderWay[0].Up!.Turn == right.Strikes.UnderWay[0].Up!.Turn
            && left.Strikes.UnderWay[0].Up!.Met.SequenceEqual(right.Strikes.UnderWay[0].Up!.Met)
            && left.Strikes.UnderWay[0].Lunge!.Place == right.Strikes.UnderWay[0].Lunge!.Place
            && left.Strikes.Shots.Count == right.Strikes.Shots.Count
            && left.Strikes.Shots[0].Deed == right.Strikes.Shots[0].Deed
            && left.LitCharges.SequenceEqual(right.LitCharges)
            && left.PlacedCharges.SequenceEqual(right.PlacedCharges)
            && left.NextPlacedChargeOrdinal == right.NextPlacedChargeOrdinal
            && left.PlayerDoing == right.PlayerDoing
            && left.PlayerGuard == right.PlayerGuard
            && left.GuardBreath == right.GuardBreath
            && left.ActiveSwingWeaponId == right.ActiveSwingWeaponId
            && left.StrikesOwnsActiveSwing == right.StrikesOwnsActiveSwing
            && left.ActorDoings.SequenceEqual(right.ActorDoings)
            && left.StrikesPlayerPressure!.Left == right.StrikesPlayerPressure!.Left
            && left.StrikesPlayerPressure.Threats.SequenceEqual(right.StrikesPlayerPressure.Threats)
            && left.PlayerPressureLeft == right.PlayerPressureLeft
            && left.ActorThreats.SequenceEqual(right.ActorThreats)
            && left.ActorOrigins.SequenceEqual(right.ActorOrigins)
            && left.PlayerHands == right.PlayerHands,
        seed => new FightingStateCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.TravelRoads, new RoadTravelCodec(identity),
        new RoadTravelSaveSnapshot(
            Clock: new ClockState(1250.5, 50.5)
            {
                Passages = [new PassageState("travelling", 1200.0, null, 0.0, null, Inside: false)],
                StoppedBy = new Interruption("bridge-toll", "Stopped at bridge-toll."),
            },
            Travel: new WorldsTravelState(
                Road: "trip-leg-0",
                Metres: 420.25,
                Since: 1200.0,
                Speed: 10.0,
                Passed: 1,
                Direction: RoadDirection.Forward,
                Phase: TravelPhase.Paused)
            {
                Playback = 37.5,
                Arrived = false,
                Destination = 1200.0,
                Held = new Held(Halt.Gate, "bridge-toll"),
                Pending = new WorldsTravelStop("bridge-toll", "Stopped at bridge-toll.", 1250.5),
                WaitUntil = null,
                Landing = new TravelLanding("meeting:caravan-1", new Spot("land", new Vector3(420.25f, 14f, 0f), Quaternion.Identity)),
                LastLanding = new TripEnd(TripOutcome.NoRoom, "No room for caravan-1.", new ActorId(42UL)),
                Legs =
                [
                    new RouteLegState("trip-leg-0", 0.0, 1200.0, RoadDirection.Forward, "crossing-a"),
                    new RouteLegState("trip-leg-1", 0.0, 850.0, RoadDirection.Backward, null),
                ],
                LegIndex = 0,
                Goal = "Port Lee",
                Elapsed = 50.5,
                Distance = 420.25,
                Costs =
                [
                    new TravelCost("fatigue", 0.125),
                    new TravelCost("satiety", 1.8),
                ],
                ConditionNote = "rain",
                SliceMetres = 400.0,
                SliceSince = 1248.5,
                SliceRates =
                [
                    new TravelCostRate("fatigue", 0.0, 0.002),
                    new TravelCostRate("satiety", 0.0005, 0.03),
                ],
                ConditionUntil = 1300.0,
                ConditionUntilMetres = 900.0,
            },
            Ranges:
            [
                new RangePairState(
                    "watch-1",
                    InRange: true,
                    EnteredAt: 1249.0,
                    LastFirst: new Spot("land", new Vector3(420.25f, 14f, 0f)),
                    LastSecond: new Spot("land", new Vector3(430f, 14f, 0f))),
            ],
            Meeting: new MeetingOffer(
                "watch-1",
                "contact",
                1249.0,
                "caravan-1",
                new Spot("land", new Vector3(420.25f, 14f, 0f)),
                new Spot("land", new Vector3(430f, 14f, 0f)),
                new Spot("land", new Vector3(424f, 14f, 0f)),
                "You meet caravan-1 on the road.")
            {
                OtherActor = new ActorId(42UL),
                Journey = "caravan-1",
                PlayerDirection = RoadDirection.Forward,
                OtherDirection = RoadDirection.Backward,
                Forced = false,
            },
            Journeys:
            [
                new JourneyState("caravan-1", "trip-leg-0", 430.0, 1249.0, 6.0, 0, [new ActorId(42UL), new ActorId(43UL)])
                {
                    Held = null,
                    Across = new Across("fallen-pine", 485.5),
                    Back = [new Vector3(430f, 14f, 0f)],
                    Rejoins = 432.0,
                },
            ],
            Roads:
            [
                new SavedRoadDefinition(
                    Name: "trip-leg-0",
                    Place: "land",
                    Points: [new Vector3(0f, 12f, 0f), new Vector3(600f, 14f, 0f), new Vector3(1200f, 15f, 0f)],
                    Gates: [new SavedRoadGate("bridge-toll", 420.25)],
                    Profile: new RoadProfile(
                        "trip-leg-0",
                        LegMode.Walk,
                        RequiresBoat: false,
                        RequiresUpstreamBoat: false,
                        RequiresPortageBoat: false,
                        Segments: [new RoadSegmentPace(0.0, 1200.0, 10.0, LegMode.Walk)],
                        RefinedLegs: 2,
                        LaunchEntryHours: 0.0)),
                new SavedRoadDefinition(
                    Name: "trip-leg-1",
                    Place: "land",
                    Points: [new Vector3(1200f, 15f, 0f), new Vector3(2050f, 11f, 0f)],
                    Gates: [],
                    Profile: new RoadProfile(
                        "trip-leg-1",
                        LegMode.Paddle,
                        RequiresBoat: true,
                        RequiresUpstreamBoat: false,
                        RequiresPortageBoat: false,
                        Segments: [new RoadSegmentPace(0.0, 850.0, 14.0, LegMode.Paddle)],
                        RefinedLegs: 0,
                        LaunchEntryHours: 0.25,
                        IgnoresSledLoad: true)),
            ],
            KnownClosedGates: ["bridge-toll"],
            Fatigue: 0.35,
            Afloat: false,
            SledWithParty: true,
            WalkLoadMultiplier: 1.15,
            RefinedLegs: 2,
            BoatWithParty: true,
            Watches:
            [
                new SavedRangeWatch(
                    "watch-1",
                    "caravan-1",
                    "caravan-1",
                    new ActorId(42UL),
                    22.0,
                    36.0,
                    "contact",
                    2.0,
                    Hostile: false,
                    DisplayName: "a road trader",
                    PatrolLoop: true),
                new SavedRangeWatch(
                    "sight:caravan-1",
                    "caravan-1",
                    "caravan-1",
                    new ActorId(42UL),
                    140.0,
                    160.0,
                    "sighting",
                    2.0,
                    Hostile: false,
                    DisplayName: "a road trader",
                    PatrolLoop: true),
            ],
            SightingStates:
            [
                new SightingWatchState(
                    Id: "player->caravan-1",
                    InRange: true,
                    InSight: true,
                    LastCheckedAt: 1248.0,
                    PendingEntryAt: null,
                    Aware: System.Text.Json.JsonSerializer.Deserialize<Aware>(
                        """{"Of":"caravan-1","How":2,"Sum":1.0,"Enough":1.0,"Since":1244.0,"Where":{"X":430.0,"Y":14.0,"Z":0.0},"Looked":1248.0,"Brought":1000000000.0,"Seen":1248.0,"Number":7,"Why":{"How":0,"Metres":42.5,"Comes":2.5,"Enough":1.0,"Each":[{"Name":"open","Factor":1.2}]}}""",
                        new System.Text.Json.JsonSerializerOptions { IncludeFields = true, TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() }),
                    LiveHow: How.Saw,
                    LiveWhat: "road-spotted",
                    EverSpotted: true,
                    LiveSure: Sure.Certain,
                    LiveWithin: 0f,
                    LiveGiveOrTake: 0.5,
                    LiveHasSpot: true),
            ],
            SightingWatches:
            [
                new SavedSightingWatch(
                    WatchId: "player->caravan-1",
                    RangeWatchId: "sight:caravan-1",
                    ObserverId: "player",
                    TargetId: "caravan-1",
                    CheckEvery: 2.0,
                    Matter: "caravan-1",
                    ObserverHolder: "player",
                    ObserverJourneyName: null,
                    TargetJourneyName: "caravan-1"),
            ],
            TraceWatches:
            [
                new SavedTraceWatch(
                    WatchId: "bend-tracks",
                    RangeWatchId: "trace-range:bend-tracks",
                    ObserverId: "player",
                    WithinMetres: 18.0,
                    ObserverHolder: "player",
                    TraceSpot: new Spot("land", new Vector3(400f, 14f, 0f)),
                    Range: 18.0,
                    ExitRange: 24.0),
            ],
            FieldRoads:
            [
                new FieldRoadState(
                    "field:cut-1234abcd",
                    "land",
                    [new FieldPoint(420.25f, 14f, 0f), new FieldPoint(460f, 13.5f, 22f), new FieldPoint(510f, 14f, 40f)],
                    [new Gate("footbridge", 44.5)]),
            ],
            KnownClosedCrossings: ["footbridge"],
            KnownClosedAreas: [101UL],
            PermanentRoads:
            [
                new SavedRoadDefinition(
                    Name: "wayfarer-road:0",
                    Place: "land",
                    Points: [new Vector3(0f, 12f, 0f), new Vector3(450f, 14f, 0f)],
                    Gates: [],
                    Profile: new RoadProfile(
                        "wayfarer-road:0",
                        LegMode.Walk,
                        RequiresBoat: false,
                        RequiresUpstreamBoat: false,
                        RequiresPortageBoat: false,
                        Segments: [new RoadSegmentPace(0.0, 450.0, 10.0, LegMode.Walk)])),
            ],
            Obstructions:
            [
                new SavedRoadObstruction("storm-timber:wayfarer-road:0", "wayfarer-road:0", 145.5),
            ]),
        1,
        (left, right) => left.Clock.Now == right.Clock.Now
            && left.Clock.Played == right.Clock.Played
            && left.Clock.StoppedBy == right.Clock.StoppedBy
            && left.Clock.Passages.SequenceEqual(right.Clock.Passages)
            && left.Travel is not null && right.Travel is not null
            && left.Travel.Road == right.Travel.Road
            && left.Travel.Metres == right.Travel.Metres
            && left.Travel.Phase == right.Travel.Phase
            && left.Travel.Held == right.Travel.Held
            && left.Travel.Pending == right.Travel.Pending
            && left.Travel.Landing == right.Travel.Landing
            && left.Travel.LastLanding == right.Travel.LastLanding
            && left.Travel.Goal == right.Travel.Goal
            && left.Travel.Elapsed == right.Travel.Elapsed
            && left.Travel.Distance == right.Travel.Distance
            && (left.Travel.Legs ?? []).SequenceEqual(right.Travel.Legs ?? [])
            && (left.Travel.Costs ?? []).SequenceEqual(right.Travel.Costs ?? [])
            && (left.Travel.SliceRates ?? []).SequenceEqual(right.Travel.SliceRates ?? [])
            && left.Ranges.SequenceEqual(right.Ranges)
            && left.Meeting == right.Meeting
            && left.Journeys.Count == right.Journeys.Count
            && left.Journeys[0].Name == right.Journeys[0].Name
            && left.Journeys[0].Across == right.Journeys[0].Across
            && left.Journeys[0].People.SequenceEqual(right.Journeys[0].People)
            && (left.Journeys[0].Back ?? []).SequenceEqual(right.Journeys[0].Back ?? [])
            && left.Roads.Count == right.Roads.Count
            && left.Roads[0].Points.SequenceEqual(right.Roads[0].Points)
            && left.Roads[0].Gates.SequenceEqual(right.Roads[0].Gates)
            && left.Roads[0].Profile.Segments.SequenceEqual(right.Roads[0].Profile.Segments)
            && left.Roads[1].Profile.IgnoresSledLoad == right.Roads[1].Profile.IgnoresSledLoad
            && left.KnownClosedGates.SequenceEqual(right.KnownClosedGates)
            && left.Fatigue == right.Fatigue
            && left.Afloat == right.Afloat
            && left.SledWithParty == right.SledWithParty
            && left.BoatWithParty == right.BoatWithParty
            && left.WalkLoadMultiplier == right.WalkLoadMultiplier
            && left.RefinedLegs == right.RefinedLegs
            && left.SavedWatches.SequenceEqual(right.SavedWatches)
            && left.SavedSightingStates.Count == right.SavedSightingStates.Count
            && left.SavedSightingStates[0].Id == right.SavedSightingStates[0].Id
            && left.SavedSightingStates[0].InRange == right.SavedSightingStates[0].InRange
            && left.SavedSightingStates[0].InSight == right.SavedSightingStates[0].InSight
            && left.SavedSightingStates[0].LastCheckedAt == right.SavedSightingStates[0].LastCheckedAt
            && left.SavedSightingStates[0].LiveHow == right.SavedSightingStates[0].LiveHow
            && left.SavedSightingStates[0].LiveWhat == right.SavedSightingStates[0].LiveWhat
            && left.SavedSightingStates[0].LiveSure == right.SavedSightingStates[0].LiveSure
            && left.SavedSightingStates[0].LiveGiveOrTake == right.SavedSightingStates[0].LiveGiveOrTake
            && left.SavedSightingStates[0].LiveHasSpot == right.SavedSightingStates[0].LiveHasSpot
            && left.SavedSightingStates[0].EverSpotted == right.SavedSightingStates[0].EverSpotted
            && left.SavedSightingStates[0].Aware is Aware la && right.SavedSightingStates[0].Aware is Aware ra
            && la.Of == ra.Of && la.How == ra.How && la.Sum == ra.Sum && la.Enough == ra.Enough
            && la.Where == ra.Where && la.Looked == ra.Looked && la.Brought == ra.Brought && la.Number == ra.Number
            && la.Why is not null && ra.Why is not null && la.Why.How == ra.Why.How && la.Why.Each.SequenceEqual(ra.Why.Each)
            && left.SavedSightingWatches.SequenceEqual(right.SavedSightingWatches)
            && left.SavedTraceWatches.SequenceEqual(right.SavedTraceWatches)
            && left.SavedFieldRoads.Count == right.SavedFieldRoads.Count
            && left.SavedFieldRoads[0].Name == right.SavedFieldRoads[0].Name
            && left.SavedFieldRoads[0].Place == right.SavedFieldRoads[0].Place
            && left.SavedFieldRoads[0].Points.SequenceEqual(right.SavedFieldRoads[0].Points)
            && left.SavedFieldRoads[0].Gates.SequenceEqual(right.SavedFieldRoads[0].Gates)
            && left.SavedKnownClosedCrossings.SequenceEqual(right.SavedKnownClosedCrossings)
            && left.SavedKnownClosedAreas.SequenceEqual(right.SavedKnownClosedAreas)
            && left.SavedPermanentRoads.Count == right.SavedPermanentRoads.Count
            && left.SavedPermanentRoads[0].Name == right.SavedPermanentRoads[0].Name
            && left.SavedPermanentRoads[0].Points.SequenceEqual(right.SavedPermanentRoads[0].Points)
            && left.SavedPermanentRoads[0].Profile.Segments.SequenceEqual(right.SavedPermanentRoads[0].Profile.Segments)
            && left.SavedObstructions.SequenceEqual(right.SavedObstructions),
        seed => new RoadTravelCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.PlayerAirway, new PlayerAirwayCodec(identity),
        new PlayerAirwaySnapshot(
            ClockSeconds: 375.5d,
            Airway: new AirwayState(
                Submerged: [new ActorId(1UL), new ActorId(7UL)],
                ActiveDrowning: [new DrowningOf(new ActorId(1UL), PlayerAirway.DrowningSame), new DrowningOf(new ActorId(7UL), PlayerAirway.DrowningSame)]),
            PlayerCondition: new ConditionState(
                Count: 3L,
                Effects:
                [
                    new EffectState(PlayerAirway.NormalDrowningName, Number: 2L, Strength: 1d, First: 1d, Begins: 372.0d, Lasts: null, Times: 2L, Begun: true)
                    {
                        Taken = 2d,
                    },
                ],
                Gauges:
                [
                    new GaugeState(PlayerAirway.AirGauge.Name, Amount: 0d, Marks: [PlayerAirway.AirDepleted.Name]),
                ])),
        PlayerAirwayCodec.RecordBytes,
        (left, right) => left.ClockSeconds == right.ClockSeconds
            && left.Airway.Submerged.SequenceEqual(right.Airway.Submerged)
            && (left.Airway.ActiveDrowning ?? []).SequenceEqual(right.Airway.ActiveDrowning ?? [])
            && (left.PlayerCondition is null) == (right.PlayerCondition is null)
            && (left.PlayerCondition is null || (
                left.PlayerCondition.Count == right.PlayerCondition!.Count
                && left.PlayerCondition.Effects.SequenceEqual(right.PlayerCondition.Effects)
                && (left.PlayerCondition.Gauges ?? []).Count == (right.PlayerCondition.Gauges ?? []).Count
                && (left.PlayerCondition.Gauges ?? []).Zip(right.PlayerCondition.Gauges ?? []).All(pair =>
                    pair.First.Kind == pair.Second.Kind
                    && pair.First.Amount == pair.Second.Amount
                    && pair.First.Marks.SequenceEqual(pair.Second.Marks)
                    && pair.First.QuietUntil == pair.Second.QuietUntil
                    && pair.First.Asked == pair.Second.Asked
                    && pair.First.Rate == pair.Second.Rate))),
        seed => new PlayerAirwayCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.ItemHistories, new ItemHistoriesCodec(identity),
        new ItemHistoriesSnapshot(
            Histories:
            [
                new History("Reckoning House sealed dispatch",
                [
                    new Happened("entrusted", 360.0)
                    {
                        In = new Holder(null, new ActorId(1UL)),
                        InName = "you",
                        Where = new Spot("overworld", new Vector3(12f, 10f, -8f)),
                        WhereName = "Port Lee",
                        By = new ActorId(2UL),
                        ByName = "Margot Thibodeau",
                        Because = "overdue signal mast",
                    },
                    new Happened(Became.PutIn, 412.5)
                    {
                        In = new Holder("sled", null),
                        InName = "expedition sled",
                        Where = new Spot("overworld", new Vector3(14f, 10f, -9f)),
                        WhereName = "Port Lee",
                        By = new ActorId(1UL),
                        ByName = "you",
                    },
                ]) { Missing = 0, IsAwaited = true },
            ],
            Bindings:
            [
                new SavedFollowedBinding("Reckoning House sealed dispatch", FollowedBindingLocation.Sled, "sled", -1, ItemCatalog.MapCase.Code, IsUnique: false),
            ]),
        1,
        (left, right) => left.Histories.Count == right.Histories.Count
            && left.Histories[0].Name == right.Histories[0].Name
            && left.Histories[0].Missing == right.Histories[0].Missing
            && left.Histories[0].IsAwaited == right.Histories[0].IsAwaited
            && left.Histories[0].Lines.SequenceEqual(right.Histories[0].Lines)
            && left.Bindings.SequenceEqual(right.Bindings),
        seed => new ItemHistoriesCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.Quests, new QuestsCodec(identity),
        new QuestsSaveSnapshot(
            Clock: new ClockState(1200.5, 42.25)
            {
                Passages = [new PassageState("time-passing", 1100.0, 100.5, 0.0, null, Inside: false)],
                StoppedBy = null,
            },
            Quests: new QuestsState(
                Taken: 1L,
                Quests:
                [
                    new QuestState("silent-signal-post, 1", SilentSignalPost.KindName, 360.0)
                    {
                        Waits =
                        [
                            new QuestWaits(SilentSignalPost.DispatchDelivered, 420.0, Asks: true),
                            new QuestWaits(SilentSignalPost.DispatchLost, 420.0, Asks: false),
                        ],
                        Limits =
                        [
                            new QuestRuns(SilentSignalPost.AlmanacPress, 4200.0, 400.0),
                        ],
                        Came =
                        [
                            new QuestCame(SilentSignalPost.WordReachesYou, 400.0),
                            new QuestCame(SilentSignalPost.Accepted, 420.0),
                        ],
                        Asker = "Margot Thibodeau",
                        AskedAt = 400.0,
                        Answer = QuestAnswer.Yes,
                        AnsweredAt = 420.0,
                    },
                ]),
            Asks:
            [
                new FrontierAskState(
                    QuestName: "silent-signal-post, 1",
                    OriginTownKey: "town:Port Lee",
                    OriginTownName: "Port Lee",
                    OriginService: "inn",
                    AskerName: "Margot Thibodeau",
                    DestinationTownKey: "town:Brackwater",
                    DestinationTownName: "Brackwater",
                    DispatchName: SilentSignalPost.BaseDispatchName,
                    DeadlineSeconds: 4200.0,
                    DeliveryHandedOver: false),
            ],
            Notes:
            [
                new FrontierAskNote(
                    Id: "ask:silent-signal-post, 1",
                    QuestName: "silent-signal-post, 1",
                    Heading: "Silent signal post — Brackwater",
                    Speaker: "Margot Thibodeau",
                    RecordedAtSeconds: 420.0,
                    Body: "Carrying the Reckoning House sealed dispatch upriver to Brackwater.",
                    Settled: false),
            ]),
        1,
        (left, right) => left.Clock.Now == right.Clock.Now
            && left.Clock.Played == right.Clock.Played
            && left.Clock.Passages.SequenceEqual(right.Clock.Passages)
            && left.Quests.Taken == right.Quests.Taken
            && left.Quests.Quests.Count == right.Quests.Quests.Count
            && left.Quests.Quests[0].Name == right.Quests.Quests[0].Name
            && left.Quests.Quests[0].Kind == right.Quests.Quests[0].Kind
            && left.Quests.Quests[0].Waits.SequenceEqual(right.Quests.Quests[0].Waits)
            && left.Quests.Quests[0].Limits.SequenceEqual(right.Quests.Quests[0].Limits)
            && left.Quests.Quests[0].Came.SequenceEqual(right.Quests.Quests[0].Came)
            && left.Quests.Quests[0].Asker == right.Quests.Quests[0].Asker
            && left.Quests.Quests[0].AskedAt == right.Quests.Quests[0].AskedAt
            && left.Quests.Quests[0].Answer == right.Quests.Quests[0].Answer
            && left.Quests.Quests[0].AnsweredAt == right.Quests.Quests[0].AnsweredAt
            && left.Asks.SequenceEqual(right.Asks)
            && left.Notes.SequenceEqual(right.Notes),
        seed => new QuestsCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.PlayerLocations, new LocationStateCodec(identity),
        new LocationState(
        [
            new ReturnEntry("dungeon:crypt-alpha", new Spot("land", new Vector3(128.5f, 64.25f, -312.75f), 0.75f)),
            new ReturnEntry("vault:sanctum", new Spot("dungeon:crypt-alpha", new Vector3(12.25f, 4.0f, -18.5f), -1.25f)),
        ]),
        LocationStateCodec.RecordBytes,
        (left, right) => left.Returns.SequenceEqual(right.Returns),
        seed => new LocationStateCodec(identity with { Seed = seed })),
    SavedForm.For(SaveManifest.TownRoutines, new TownRoutinesCodec(identity),
        new TownRoutinesSnapshot(
            TownKey: "town:Port Lee",
            WeatherShelter: new WeatherShelterState(SpellSince: 425.0d, Sheltering: [new ActorId(11UL), new ActorId(22UL)]),
            LastBadWeatherEndedSeconds: 510.5d,
            Errands:
            [
                new SavedErrandEntry(
                    Who: new ActorId(22UL),
                    What: "fetch-watch",
                    SinceSeconds: 480.0d,
                    Activity: "fetch-watch",
                    UntilSeconds: 540.0d,
                    DestinationAnchorId: "market:1,1:1,1",
                    Indoors: false,
                    ReasonTag: "errand-fetch-watch"),
            ],
            WeatherClock: new WeatherShelterClockState(
                WasBadWeather: true,
                SpellSinceSeconds: 425.0d,
                LastObservedMinute: 6362L,
                Precipitation:
                [
                    new ChannelOnsetPoint(0.0d, WeatherShelterClockState.SettledSentinel),
                    new ChannelOnsetPoint(0.80d, 6361L),
                ],
                Cold:
                [
                    new ChannelOnsetPoint(0.0d, WeatherShelterClockState.SettledSentinel),
                    new ChannelOnsetPoint(0.40d, 6361L),
                ],
                Wind:
                [
                    new ChannelOnsetPoint(0.0d, WeatherShelterClockState.SettledSentinel),
                    new ChannelOnsetPoint(0.55d, 6361L),
                ])),
        TownRoutinesCodec.RecordBytes,
        TownRoutinesSnapshot.ContentEquals,
        seed => new TownRoutinesCodec(identity with { Seed = seed })),
];

// --- known places (#9471): home first, then the journal, newest first, entrances marked as such --------
IReadOnlyList<KnownPlace> known = KnownPlaces.List(homeMarker,
[
    .. journal.Entries,
    new DiscoveryEntry(7, 7, PoiKind.DungeonEntrance, 1792, 1792, DiscoveryStage.Seen, 50, 60),
    new DiscoveryEntry(9, 9, PoiKind.VantagePoint, 2304, 2304, DiscoveryStage.Visited, 45, 55),
]);
Check.That(known.Count == 4 && known[0].Key == KnownPlaces.HomeKey && known[0].Kind == KnownPlaceKind.Home
    && known[0].Position == new System.Numerics.Vector2(-1234.5f, 2048.25f), "home is the first known place, where its marker stands");
Check.That(known[1].Kind == KnownPlaceKind.Entrance && known[2].Kind == KnownPlaceKind.Visited && known[2].Name == "Vantage point"
    && known[3].Kind == KnownPlaceKind.Seen && known[3].Name == "Ruin", "journal places follow, newest first, an entrance marked whatever its stage");
Check.That(known[0].Site == PoiKind.None && known[1].Site == PoiKind.DungeonEntrance && known[2].Site == PoiKind.VantagePoint && known[3].Site == PoiKind.Ruin,
    "each found place carries what stands there, so the horizon draws its shape (#9781); home has none");
// The map is the expedition's layer (#9553): a cave mouth found on foot stays a walking landmark.
Check.That(known.All(place => place.Name != "Cave mouth") && !KnownPlaces.IsMapSite(PoiKind.CaveMouth) && !KnownPlaces.IsMapSite(PoiKind.StandingStones),
    "walking landmarks stay off the map's places");
Check.That(known.Select(place => place.Key).Distinct().Count() == known.Count, "every known place has its own key");
IReadOnlyList<KnownPlace> withSled = KnownPlaces.List(homeMarker, journal.Entries, new System.Numerics.Vector2(40, 50));
Check.That(withSled[1].Key == KnownPlaces.SledKey && withSled[1].Kind == KnownPlaceKind.Sled && withSled.Count == journal.Entries.Count(entry => KnownPlaces.IsMapSite(entry.Kind)) + 2,
    "a sled left behind is a known place, after home");
// A designed continent (#9817, #9875): its settlements are known from the start, after home and the sled, each
// with its role, and nothing past the world's bounds is listed.
IReadOnlyList<KnownPlace> bounded = KnownPlaces.List(homeMarker,
    [
        new DiscoveryEntry(7, 7, PoiKind.DungeonEntrance, 1792, 1792, DiscoveryStage.Seen, 50, 60),
        new DiscoveryEntry(9, 9, PoiKind.Ruin, 2304, -90_000, DiscoveryStage.Seen, 45, 55),
    ],
    new System.Numerics.Vector2(40, 50), [("Saltmouth", SettlementKind.Port, 62_000, -129_000)], at => at.Y > -80_000);
Check.That(bounded.Count == 4 && bounded[2].Kind == KnownPlaceKind.Town && bounded[2].Role == SettlementKind.Port && bounded[2].Name == "Saltmouth"
    && bounded[2].Position == new System.Numerics.Vector2(62_000, -129_000)
    && bounded[3].Kind == KnownPlaceKind.Entrance && bounded.All(place => place.Site != PoiKind.Ruin),
    "settlements are known places from the start with their role, and a place past the bounds is not listed");
// Crowded places draw as one marker at a zoom (#9553): grouped by how near they are, never home or the sled.
KnownPlace[] crowd = [
    new(KnownPlaces.HomeKey, "Home", KnownPlaceKind.Home, new(10, 10)),
    new("poi:a", "Ruin", KnownPlaceKind.Seen, new(20, 20)),
    new("poi:b", "Ruin", KnownPlaceKind.Seen, new(60, 40)),
    new("poi:c", "Vantage point", KnownPlaceKind.Visited, new(900, 900)),
];
IReadOnlyList<PlaceCluster> wide = PlaceClusters.Group(crowd, 500), close = PlaceClusters.Group(crowd, 10);
Check.That(wide.Count == 3 && wide.Count(cluster => cluster.Count == 2) == 1 && wide.Single(cluster => cluster.Count == 2).Position == new System.Numerics.Vector2(40, 30)
    && wide.Any(cluster => cluster.Single && cluster.First.Kind == KnownPlaceKind.Home), "places crowded at a far zoom draw as one cluster at their centre; home stays itself");
Check.That(close.Count == 4 && close.All(cluster => cluster.Single), "zooming in separates a cluster into its places");
// Grouping follows how close the markers are, not a world grid: two places 2 m apart either side of
// any grid line join, and two 704 m apart in what a 500 m grid would call one cell do not.
KnownPlace[] seam = [
    new("poi:d", "Ruin", KnownPlaceKind.Seen, new(499, 100)),
    new("poi:e", "Ruin", KnownPlaceKind.Seen, new(501, 100)),
    new("poi:f", "Ruin", KnownPlaceKind.Seen, new(1, 1)),
    new("poi:g", "Ruin", KnownPlaceKind.Seen, new(499, 499)),
];
IReadOnlyList<PlaceCluster> acrossSeam = PlaceClusters.Group(seam[..2], 10), apart = PlaceClusters.Group(seam[2..], 500);
Check.That(acrossSeam.Count == 1 && acrossSeam[0].Count == 2, "two places beside each other across a grid line draw as one cluster");
Check.That(apart.Count == 2 && apart.All(cluster => cluster.Single), "two places further apart than the reach stay two markers");
KnownPlace[] chain = [new("poi:h", "Ruin", KnownPlaceKind.Seen, new(495, 100)), new("poi:i", "Ruin", KnownPlaceKind.Seen, new(513, 100)),
    new("poi:j", "Ruin", KnownPlaceKind.Seen, new(504, 100))];
Check.That(PlaceClusters.Group(chain, 10).Count == 1 && PlaceClusters.Group([.. chain.Reverse()], 10).Count == 1,
    "a place close to a cluster's member joins it, whatever order the places come in");

// An actors' ledger no session could have written is refused (#12607).
void NoLedger(LedgerState<ActorChanges, string> impossible, string why) => Check.Throws<InvalidOperationException>(() => new ActorLedgerCodec(identity).Encode(impossible), why);
LedgerEntry<ActorChanges, string>[] everyone = [.. actors.Entries];
HerdEntry mammoths = actors.Herds[1];
NoLedger(actors with { Entries = [everyone[0], everyone[0]] }, "an actor is saved once");
NoLedger(actors with { Entries = [everyone[1], everyone[0]] }, "the actors are saved in order");
NoLedger(actors with { Entries = [everyone[0] with { WorkedOut = double.NaN }] }, "an actor's times are on the clock");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(-1) }] }, "nobody has less than no health");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, new UsedUp(0, 5)) }] }, "what is used up is at least one");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, new UsedUp(1, double.NaN)) }] }, "and was used at a time on the clock");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, AfraidUntil: double.PositiveInfinity) }] }, "and nobody is afraid for good");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(0u, null, 0d, null, [])) }] }, "an actor's dice cannot be zero (#13246)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "pursue", double.NaN, null, [])) }] }, "a mind's commitment duration must be finite (#13246)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "pursue", 0.5d, -0.1d, [])) }] }, "a mind's next-look timer cannot be negative (#13246)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "pursue", 0.5d, 0.2d, [0.1d, 0.2d, 0.3d, 0.4d, 0.5d])) }] }, "a mind cannot store more pending sees timers than allowed (#13246)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "pursue", 0.5d, 0.2d, [], "hunt player", -1d, null)) }] }, "a quarry commitment duration cannot be negative (#13246)");
CourageSave validCourage = new(1, 0.8d, 52f, 0, false, 0d, [1, 0, 0], [], 0.25d, [11UL], [], [new SavedFearCause("any", "startled", 100d, 10d, 20d)], 1f, 2f);
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { Heart = 3 })) }] }, "a courage heart enum past Broken is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { ForSeconds = -0.1d })) }] }, "a courage negative ForSeconds is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { SafeSeconds = double.NaN })) }] }, "a courage non-finite SafeSeconds is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { Sum = float.PositiveInfinity })) }] }, "a courage non-finite Sum is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { Broke = -1 })) }] }, "a courage negative Broke count is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { Heart = 2, FightsOn = true })) }] }, "a courage FightsOn with non-Steady heart is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { Seen = [1, 0] })) }] }, "a courage Seen array of wrong length is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { Seen = [-1, 0, 0] })) }] }, "a courage negative Seen count is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { Coming = [new SavedLossToCome(3, 0.2d)] })) }] }, "a courage Coming loss past Leader is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { Coming = [new SavedLossToCome(0, -0.1d)] })) }] }, "a courage negative Coming delay is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { LookInSeconds = -0.2d })) }] }, "a courage negative LookInSeconds is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { KnownLostActors = [0UL] })) }] }, "a courage zero KnownLostActors id is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { KnownLostActors = [11UL, 11UL] })) }] }, "a courage duplicate KnownLostActors id is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { PendingLostActors = [new SavedPendingPackLoss(12UL, -0.1d)] })) }] }, "a courage negative PendingLostActors delay is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { PendingLostActors = [new SavedPendingPackLoss(12UL, 0.1d), new SavedPendingPackLoss(12UL, 0.2d)] })) }] }, "a courage duplicate PendingLostActors id is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { FearCauses = [new SavedFearCause("   ", "hurt", 50d, 10d, 20d)] })) }] }, "a courage blank FearCause Toward is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { FearCauses = [new SavedFearCause("any", "hurt", 50d, 0d, 20d)] })) }] }, "a courage non-positive FearCause Fear is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { FearCauses = [new SavedFearCause("any", "hurt", double.NaN, 10d, 20d)] })) }] }, "a courage non-finite FearCause SinceSeconds is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { FearCauses = [new SavedFearCause("any", "hurt", 50d, 10d, 0d)] })) }] }, "a courage non-positive FearCause FadesSeconds is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { FleeFromX = 5f, FleeFromZ = null })) }] }, "a courage half-populated FleeFrom is refused (#13266)");
NoLedger(actors with { Entries = [everyone[0] with { Kept = new ActorChanges(null, Mind: new MindSave(1u, "flee", 0.5d, 0.2d, [], Courage: validCourage with { FleeFromX = float.NaN, FleeFromZ = 1f })) }] }, "a courage non-finite FleeFrom is refused (#13266)");
NoLedger(actors with { Herds = [mammoths, mammoths] }, "a herd is saved once");
NoLedger(actors with { Herds = [mammoths with { Since = double.NaN }] }, "a herd's loss counts from a time on the clock");
NoLedger(actors with { Herds = [mammoths with { LastBorn = -1 }] }, "a herd's last birth has a time on the clock");
NoLedger(actors with { Herds = [mammoths with { Members = [0, 11] }] }, "a herd has no animal that was never born");
NoLedger(actors with { Herds = [mammoths with { Members = [1, 1] }] }, "a herd has an animal once");
NoLedger(actors with { Herds = [mammoths with { Born = 9 }] }, "a herd that began with ten has borne ten");
NoLedger(actors with { Herds = [mammoths with { Key = new string('m', 600) }] }, "a name past all sense is not saved");

// --- the manifest names every saved key, once ------------------------------------------------------
Check.That(SaveManifest.All.Count == forms.Length, $"the manifest lists {SaveManifest.All.Count} keys but {forms.Length} codecs write one");
Check.That(forms.Select(form => form.Key).ToHashSet().SetEquals(SaveManifest.All), "every codec must write a key the manifest lists");
string[] names = [.. SaveManifest.All.SelectMany(key => new[] { key.Key, key.BackupKey })];
Check.That(names.Distinct().Count() == names.Length, "keys and backup keys must all be distinct");
Check.That(SaveManifest.All.Select(key => key.Magic).Distinct().Count() == SaveManifest.All.Count, "every key must have its own magic");
Check.That(SaveManifest.All.All(key => key.BackupKey == key.Key + ".backup"), "a key's backup is kept beside it");

foreach (SavedForm form in forms)
{
    form.Run(Check.That);
}

// --- the restore rule, as the product applies it to every key -------------------------------------
TerrainOverlayCodec overlayCodec = new(identity);
byte[] honest = overlayCodec.Encode(overlay);
SaveRestoreDecision<TerrainOverlaySnapshot> absent = SaveRestore.Decide(false, [], overlayCodec);
Check.That(absent.Outcome == SaveRestoreOutcome.Absent && absent.State is null && !absent.KeepsBackup, "nothing stored must restore as absent");
SaveRestoreDecision<TerrainOverlaySnapshot> restored = SaveRestore.Decide(true, honest, overlayCodec);
Check.That(restored.Outcome == SaveRestoreOutcome.Restored && restored.State is not null
    && restored.State.Entries.SequenceEqual(overlay.Entries) && !restored.KeepsBackup, "a save for this world must restore");
byte[] otherWorld = new TerrainOverlayCodec(identity with { Seed = Seed + 1 }).Encode(new TerrainOverlaySnapshot(Seed + 1, []));
SaveRestoreDecision<TerrainOverlaySnapshot> discarded = SaveRestore.Decide(true, otherWorld, overlayCodec);
Check.That(discarded.Outcome == SaveRestoreOutcome.Discarded && discarded.State is null && discarded.KeepsBackup,
    "a save for another world must be discarded and kept as the backup");
SaveRestoreDecision<TerrainOverlaySnapshot> emptyBlob = SaveRestore.Decide(true, [], overlayCodec);
Check.That(emptyBlob.Outcome == SaveRestoreOutcome.Discarded && !emptyBlob.KeepsBackup, "an empty stored blob is discarded with nothing to back up");
byte[] olderGenerator = new TerrainOverlayCodec(identity with { GeneratorVersion = identity.GeneratorVersion - 1 }).Encode(overlay);
Check.That(SaveRestore.Decide(true, olderGenerator, overlayCodec).Outcome == SaveRestoreOutcome.Discarded,
    "a save from another generator version must be discarded");

// --- the overlay's stored form is the one earlier sessions wrote ----------------------------------
// The shared envelope took over the overlay's header without changing a byte of it, so overlays
// saved before the envelope still restore. Pinned as literal layout, not restated arithmetic.
Check.That(honest.Length == 32 + (2 * 26), $"two overlay cells must store 84 bytes, stored {honest.Length}");
Check.That(BinaryPrimitives.ReadUInt32LittleEndian(honest) == 0x4F54_5343 && BinaryPrimitives.ReadInt32LittleEndian(honest.AsSpan(4)) == 1,
    "the overlay keeps its first magic and schema");
Check.That(BinaryPrimitives.ReadInt64LittleEndian(honest.AsSpan(32)) == -3 && BinaryPrimitives.ReadUInt16LittleEndian(honest.AsSpan(32 + 24)) == TerrainConstants.EmptyMaterial,
    "an overlay record is three coordinates then the material");

// --- records the header cannot judge -----------------------------------------------------------
byte[] swapped = [.. honest];
Array.Copy(honest, 32, swapped, 32 + 26, 26);
Array.Copy(honest, 32 + 26, swapped, 32, 26);
Check.That(Refuses(overlayCodec, swapped), "an overlay whose records are out of canonical order must be refused");
BlockEntityCodec entityCodec = new(identity);
byte[] badEntityKind = entityCodec.Encode(entities);
badEntityKind[32 + 24] = 99;
Check.That(Refuses(entityCodec, badEntityKind), "a block entity of an unknown kind must be refused");
PlayerContinuationCodec playerCodec = new(identity, MaximumHealth);
Check.That(Throws(() => playerCodec.Encode(player with { Health = MaximumHealth + 1 })), "a continuation past maximum health cannot be saved");
Check.That(Throws(() => playerCodec.Encode(player with { FeetX = double.NaN })), "a continuation that is not a position cannot be saved");
Check.That(Throws(() => playerCodec.Encode(player with { Stance = CharacterStance.Standing, StandWaits = true })), "a standing continuation cannot wait to stand (#13193)");
Check.That(Throws(() => playerCodec.Encode(player with { HasLastSound = false, LastSoundX = 1.0 })), "recovery coordinates without HasLastSound cannot be saved (#13193)");
Check.That(Throws(() => playerCodec.Encode(player with { HasLastSound = true, LastSoundX = double.NaN })), "non-finite recovery spot cannot be saved (#13193)");
byte[] badStance = playerCodec.Encode(player);
badStance[SaveEnvelope.HeaderBytes + (sizeof(double) * 5) + (sizeof(int) * 4)] = 9;
Check.That(Refuses(playerCodec, badStance), "a continuation with an unknown stance code must be refused (#13193)");
byte[] badWaitFlag = playerCodec.Encode(player);
badWaitFlag[SaveEnvelope.HeaderBytes + (sizeof(double) * 5) + (sizeof(int) * 4) + 1] = 2;
Check.That(Refuses(playerCodec, badWaitFlag), "a continuation with an invalid boolean flag must be refused (#13193)");
PlayerContinuation standingClean = new(12.5, 4.0, -8.5, 0.2, -0.1, 15, 0, 50, 1);
Check.Equal(standingClean, playerCodec.Decode(playerCodec.Encode(standingClean)), "default standing continuation without last-sound spot round-trips cleanly (#13193)");
PlayerContinuation crouchedSubmergedWader = standingClean with
{
    Stance = CharacterStance.Crouched,
    WaterState = WaterState.Submerged,
    WaterCurrentExposure = 0.5f,
    AirwaysSubmerged = true,
    WaterSwimming = false,
};
Check.Equal(crouchedSubmergedWader, playerCodec.Decode(playerCodec.Encode(crouchedSubmergedWader)),
    "crouched submerged wader WaterSaveState preserves Swimming=false across round-trip (#13244)");
Check.That(Throws(() => playerCodec.Encode(standingClean with { WaterState = (WaterState)9 })), "unknown WaterState cannot be saved (#13244)");
Check.That(Throws(() => playerCodec.Encode(standingClean with { WaterCurrentExposure = -0.1f })), "negative water current exposure cannot be saved (#13244)");
Check.That(Throws(() => playerCodec.Encode(standingClean with { WaterCurrentExposure = float.NaN })), "non-finite water current exposure cannot be saved (#13244)");
Check.That(Throws(() => playerCodec.Encode(standingClean with { WaterState = WaterState.Dry, AirwaysSubmerged = true })), "Dry continuation cannot have AirwaysSubmerged (#13244)");
Check.That(Throws(() => playerCodec.Encode(standingClean with { WaterState = WaterState.Wading, WaterSwimming = true })), "Wading continuation cannot have WaterSwimming (#13244)");
Check.That(Throws(() => playerCodec.Encode(standingClean with { WaterState = WaterState.Swimming, WaterSwimming = false })), "Swimming continuation must have WaterSwimming (#13244)");
Check.That(Throws(() => playerCodec.Encode(standingClean with { WaterState = WaterState.Submerged, AirwaysSubmerged = false })), "Submerged continuation must have AirwaysSubmerged (#13244)");
byte[] badWaterState = playerCodec.Encode(player);
badWaterState[SaveEnvelope.HeaderBytes + PlayerContinuationCodec.RecordBytes - 7] = 9;
Check.That(Refuses(playerCodec, badWaterState), "a continuation with an unknown water state code must be refused (#13244)");

PlayerAirwayCodec airwayCodec = new(identity);
PlayerAirwaySnapshot emptyAirway = airwayCodec.Decode(airwayCodec.Encode(PlayerAirwaySnapshot.Empty));
Check.That(emptyAirway.ClockSeconds == 0d && emptyAirway.Airway.Submerged.Count == 0
    && emptyAirway.Airway.ActiveDrowning is null && emptyAirway.PlayerCondition is null,
    "empty PlayerAirwaySnapshot round-trips cleanly (#13244)");
Check.That(Throws(() => airwayCodec.Encode(PlayerAirwaySnapshot.Empty with { ClockSeconds = -1d })), "negative airway clock cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(PlayerAirwaySnapshot.Empty with { ClockSeconds = double.NaN })), "non-finite airway clock cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([new ActorId(0UL)])))), "zero submerged actor id cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([new ActorId(5UL), new ActorId(5UL)])))), "duplicate submerged actor id cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([new ActorId(8UL), new ActorId(2UL)])))), "out-of-order submerged actor ids cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([], [new DrowningOf(new ActorId(0UL), PlayerAirway.DrowningSame)])))), "zero active drowning actor id cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([], [new DrowningOf(new ActorId(1UL), "unknown-effect")])))), "unknown active drowning effect cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([], [new DrowningOf(new ActorId(3UL), PlayerAirway.DrowningSame), new DrowningOf(new ActorId(2UL), PlayerAirway.DrowningSame)])))), "out-of-order active drowning entries cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([]),
    new ConditionState(1, [new EffectState("bogus", 0, 1d, 1d, 5d, null, 0, true)])))), "unknown condition effect kind cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([]),
    new ConditionState(1, [new EffectState(PlayerAirway.NormalDrowningName, 1, 1d, 1d, 5d, null, 0, true)])))), "effect number >= Count cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([]),
    new ConditionState(0, [], [new GaugeState(PlayerAirway.AirGauge.Name, SurvivalRules.MaximumBreathSeconds + 1d, [])])))), "out-of-range air gauge amount cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([]),
    new ConditionState(0, [], [new GaugeState("breath", 10d, [])])))), "unknown airway gauge kind cannot be saved (#13244)");
Check.That(Throws(() => airwayCodec.Encode(new PlayerAirwaySnapshot(10d, new AirwayState([]),
    new ConditionState(0, [], [new GaugeState(PlayerAirway.AirGauge.Name, 0d, ["bogus-mark"])])))), "unknown airway gauge mark cannot be saved (#13244)");
PackUseHoldCodec packHoldCodec = new(identity);
Check.That(Throws(() => packHoldCodec.Encode(-0.1f)), "negative pack-use hold time cannot be saved (#12730)");
Check.That(Throws(() => packHoldCodec.Encode(float.NaN)), "NaN pack-use hold time cannot be saved (#12730)");
Check.That(Throws(() => packHoldCodec.Encode(PackUseHoldCodec.MaximumOwedSeconds + 1f)), "excessive pack-use hold time cannot be saved (#12730)");
PowderSmokeCodec powderCodec = new(identity);
SavedPowderCloud validCloud = new(10.5, 64.0, -4.25, 19.8f, new Vector3(1f, 1f, 1f), Vector3.Zero, Vector3.UnitZ, 2f, 0.5f, 62.5, 0.1f);
Check.That(powderCodec.Decode(powderCodec.Encode([])).Count == 0, "empty powder smoke cloud list round-trips (#12436)");
Check.That(Throws(() => powderCodec.Encode([validCloud with { WorldX = double.NaN }])), "non-finite powder smoke position cannot be saved (#12436)");
Check.That(Throws(() => powderCodec.Encode([validCloud with { Hides = -1f }])), "negative powder smoke hides cannot be saved (#12436)");
Check.That(Throws(() => powderCodec.Encode([validCloud with { AgeSeconds = -0.1f }])), "negative powder smoke age cannot be saved (#12436)");
Check.That(Throws(() => powderCodec.Encode([validCloud with { Spread = new Vector3(-1f, 1f, 1f) }])), "negative powder smoke spread cannot be saved (#12436)");
TradeStateCodec tradeCodec = new(identity);
Check.That(tradeCodec.Decode(tradeCodec.Encode(new TradeSaveSnapshot(0, 0, 0, [], [], []))).Shops.Count == 0, "empty trade snapshot round-trips (#13113)");
Check.That(Throws(() => tradeCodec.Encode(new TradeSaveSnapshot(FrontierCurrency.CoinStackMaximum + 1, 0, 0, [], [], []))), "excessive coin count cannot be saved (#13113)");
Check.That(Throws(() => tradeCodec.Encode(new TradeSaveSnapshot(0, 0, 0, [new SavedPackMark(InventorySlots.Count, "town:Port Lee/goods", Leave.No)], [], []))), "out-of-range pack mark slot cannot be saved (#13113)");
Check.That(Throws(() => tradeCodec.Encode(new TradeSaveSnapshot(0, 0, 0, [], [new SavedShopState("town:Port Lee/goods", 0, 0, 0, [new SavedShopItem(9999, 1)])], []))), "unknown shop item code cannot be saved (#13113)");
Check.That(Throws(() => tradeCodec.Encode(new TradeSaveSnapshot(0, 0, 0, [], [], [new FlowState("restock:bad", double.NaN, null)]))), "non-finite flow timestamp cannot be saved (#13113)");
byte[] twoRecords = [.. playerCodec.Encode(player)];
BinaryPrimitives.WriteInt32LittleEndian(twoRecords.AsSpan(20), 2);
Check.That(Refuses(playerCodec, [.. twoRecords, .. new byte[PlayerContinuationCodec.RecordBytes]]), "a continuation holds exactly one record");

// --- build pieces (#9729): the codec refuses pieces that cannot stand, the set refuses doubles ------
BuildPieceCodec pieceCodec = new(identity);
byte[] badMaterial = pieceCodec.Encode(pieces);
// Canonical order puts the roof (X = -4) first; make it a masonry roof.
Check.That(pieces[0].Kind == PieceKind.Roof, "the saved pieces are in canonical order, the roof first");
badMaterial[SaveEnvelope.HeaderBytes + 24 + 1] = (byte)PieceMaterial.Masonry;
Check.That(Refuses(pieceCodec, badMaterial), "a piece of a material its kind does not allow must be refused");
byte[] badTurn = pieceCodec.Encode(pieces);
badTurn[SaveEnvelope.HeaderBytes + 24 + 2] = PlacedPiece.Turns;
Check.That(Refuses(pieceCodec, badTurn), "a piece turned past three quarter turns must be refused");
Check.That(Throws(() => pieceCodec.Encode([pieces[1], pieces[0]])), "pieces out of canonical order cannot be saved");
Check.That(built.Add(pieces[0] with { Turn = 1 }) == PieceOutcome.Occupied, "a second piece of the same kind on the same anchor is refused");
Check.That(built.Add(new PlacedPiece(PieceKind.Beam, PieceMaterial.Masonry, 0, 0, 0, 0)) == PieceOutcome.NotAllowed, "a masonry beam is not a piece");
Check.That(built.Add(new PlacedPiece(PieceKind.Post, PieceMaterial.Timber, 1488, 314, -952, 0)) == PieceOutcome.Overlaps,
    "a post through a floor cuts through it");
Check.That(built.Add(new PlacedPiece(PieceKind.Post, PieceMaterial.Timber, 1488, 315, -952, 0)) == PieceOutcome.Placed,
    "a post standing on a floor's top stands");
long piecesBefore = built.Revision;
Check.That(built.RemoveWithin(new Vector3(372f, 78.5f, -238f), 3f) == 3 && built.Revision > piecesBefore && built.Count == 1,
    "a charge takes the pieces whose anchors are within its reach");

// Geometry: a wall faced from its front is met on its front face; a piece aimed at the ground stands on it,
// snapped up the grid, turned to face back toward the player; a pitched roof is met along its slope.
PlacedPiece wall = new(PieceKind.Wall, PieceMaterial.Planks, 0, 0, 0, 0);
PieceHit? wallHit = PieceGeometry.Cast([wall], new Vector3(0, 1.5f, 5f), -Vector3.UnitZ, 8f);
Check.That(wallHit is { } w && MathF.Abs(w.Distance - (5f - (PieceCatalog.WallThickness / 2))) < 1e-4f && Vector3.Distance(w.Normal, Vector3.UnitZ) < 1e-4f,
    $"a wall faced from the front is met on its front face, met {wallHit}");
Check.That(PieceGeometry.Cast([wall], new Vector3(0, 3.5f, 5f), -Vector3.UnitZ, 8f) is null, "a ray over a wall's top misses it");
PlacedPiece onGround = PieceGeometry.Place(PieceKind.Floor, PieceMaterial.Planks, new Vector3(10.1f, 78.43f, -3.9f), Vector3.UnitY, Vector3.UnitX);
Check.That(onGround.X == 40 && onGround.Y == 314 && onGround.Z == -16 && onGround.Turn == PieceGeometry.TurnFacing(-Vector3.UnitX),
    $"a floor aimed at the ground stands on it, snapped to the quarter-metre grid, placed {onGround}");
foreach (PieceKind hanging in new[] { PieceKind.Floor, PieceKind.Beam, PieceKind.Roof, PieceKind.Stairs, PieceKind.Wall })
{
    // Aimed at an underside 5 m up: the piece's own top meets it, within a step of the grid (a
    // roof's sloped top is off the grid).
    PlacedPiece under = PieceGeometry.Place(hanging, PieceCatalog.Materials(hanging)[0], new Vector3(0, 5f, 0), -Vector3.UnitY, Vector3.UnitZ);
    float top = PieceGeometry.Bounds(under).Max(bound => bound.Centre.Y + bound.Half.Y);
    Check.That(MathF.Abs(top - 5f) < PlacedPiece.GridMetres, $"a {PieceCatalog.Name(hanging)} aimed at an underside meets it, its top at {top}");
}

Check.That(Vector3.Distance(Vector3.Transform(Vector3.UnitZ, new PlacedPiece(PieceKind.Wall, PieceMaterial.Planks, 0, 0, 0, PieceGeometry.TurnFacing(Vector3.UnitX)).Rotation), Vector3.UnitX) < 1e-4f,
    "a turn faces a piece's +Z the way asked");
PlacedPiece roof = new(PieceKind.Roof, PieceMaterial.Shingles, 0, 0, 0, 0);
PieceHit? roofHit = PieceGeometry.Cast([roof], new Vector3(0, 5f, 0), -Vector3.UnitY, 8f);
float ridge = PieceCatalog.RoofRun / 2 * MathF.Tan(PieceCatalog.RoofPitch);
Check.That(roofHit is { } r && r.Normal.Y > 0.7f && r.Normal.Z > 0.3f && MathF.Abs(r.Point.Y - (ridge + (PieceCatalog.RoofThickness / MathF.Cos(PieceCatalog.RoofPitch)))) < 0.05f,
    $"a roof is met on its pitched top, facing up and toward its low (+Z) eaves, met {roofHit}");

// Sockets (#9730): a wall aimed at a floor's edge stands on that edge, along it, facing the player;
// a second wall at the end of the first continues the line; a roof aimed at a wall's top rests its
// eaves on the wall; walls meeting at a corner or a post at a wall's end do not clash, a wall
// through another does.
PlacedPiece floor = new(PieceKind.Floor, PieceMaterial.Planks, 0, 0, 0, 0);
PlacedPiece? edgeWall = PieceGeometry.Snap(floor, PieceKind.Wall, PieceMaterial.Planks, new Vector3(0.1f, 0.2f, 0.95f), -Vector3.UnitZ);
Check.That(edgeWall is { } e && e.Anchor == new Vector3(0, PieceCatalog.FloorThickness, PieceCatalog.FloorSide / 2)
    && Vector3.Dot(Vector3.Transform(Vector3.UnitZ, e.Rotation), Vector3.UnitZ) > 0.99f,
    $"a wall aimed at a floor's +Z edge stands on it, facing back toward the player, placed {edgeWall}");
PlacedPiece firstWall = edgeWall!.Value;
PlacedPiece? nextWall = PieceGeometry.Snap(firstWall, PieceKind.Wall, PieceMaterial.Planks, firstWall.Anchor + new Vector3(1.1f, 1f, 0), -Vector3.UnitZ);
Check.That(nextWall is { } n && n.Anchor == firstWall.Anchor + new Vector3(PieceCatalog.WallWidth, 0, 0) && n.Turn == firstWall.Turn,
    $"a wall aimed at a wall's end continues its line, placed {nextWall}");
PlacedPiece? eaves = PieceGeometry.Snap(firstWall, PieceKind.Roof, PieceMaterial.Shingles, firstWall.Anchor + new Vector3(0, PieceCatalog.WallHeight, -0.1f), -Vector3.UnitZ);
Check.That(eaves is { } roofOnWall && MathF.Abs(roofOnWall.Anchor.Y - (firstWall.Anchor.Y + PieceCatalog.WallHeight)) < 1e-4f
    && MathF.Abs(MathF.Abs(roofOnWall.Anchor.Z - firstWall.Anchor.Z) - (PieceCatalog.RoofRun / 2)) < 1e-4f,
    $"a roof aimed at a wall's top rests its eaves on the wall, placed {eaves}");
Check.That(PieceGeometry.Snap(floor, PieceKind.Beam, PieceMaterial.Timber, Vector3.Zero, Vector3.UnitZ) is null, "a floor has no socket for a beam");
PlacedPiece cornerWall = new(PieceKind.Wall, PieceMaterial.Planks, 4, 1, 0, 1);
PlacedPiece endPost = new(PieceKind.Post, PieceMaterial.Timber, 4, 1, 4, 0);
PlacedPiece throughWall = new(PieceKind.Wall, PieceMaterial.Planks, 0, 1, 6, 1);
Check.That(!PieceGeometry.Clash(firstWall, cornerWall, BuildPieceSet.OverlapTolerance) && !PieceGeometry.Clash(firstWall, endPost, BuildPieceSet.OverlapTolerance)
    && PieceGeometry.Clash(firstWall, throughWall, BuildPieceSet.OverlapTolerance),
    "walls meeting at a corner and a post at a wall's end stand together; a wall through a wall clashes");
BuildPieceSet clashing = new();
clashing.Add(firstWall);
Check.That(clashing.Add(throughWall) == PieceOutcome.Overlaps && clashing.Check(cornerWall) == PieceOutcome.Placed,
    "the set refuses a piece that cuts through one standing, and allows one that meets it at a corner");

// --- remnants (#9731): a charge breaks what it reaches and destroys what it is in the middle of -----
RemnantCodec remnantCodec = new(identity);
Check.That(Throws(() => remnantCodec.Encode([broken[0] with { Craters = [] }])), "a remnant without a crater cannot be saved");
byte[] noCraters = remnantCodec.Encode(broken);
noCraters[SaveEnvelope.HeaderBytes + BuildPieceCodec.RecordBytes] = 0;
Check.That(Refuses(remnantCodec, noCraters), "a stored remnant claiming no craters must be refused");

BuildPieceSet standing = new();
PlacedPiece blastWall = new(PieceKind.Wall, PieceMaterial.Planks, 0, 0, 0, 0);
PlacedPiece blastFloor = new(PieceKind.Floor, PieceMaterial.Planks, 40, 0, 0, 0);
standing.Add(blastWall);
standing.Add(blastFloor);
RemnantSet broke = new();
PieceBlast endBlast = broke.Blast(standing, new Crater(new Vector3(1f, 1.25f, 0f), 0.9f));
Check.That(endBlast.Remnants == 1 && endBlast.Destroyed == 0 && standing.Count == 1 && broke.Count == 1
    && broke.Remnants[0].ShareLeft() is > 0.5f and < 1f && endBlast.Changed.Count == 1,
    $"a charge at a wall's end bites a crater out of it and leaves the rest standing as a remnant, {endBlast}");
PieceBlast secondBlast = broke.Blast(standing, new Crater(new Vector3(-0.5f, 1.25f, 0f), 0.6f));
Check.That(secondBlast.Remnants == 0 && broke.Remnants[0].Craters.Count == 2, "a second charge reaching a remnant bites it again");
PieceBlast coreBlast = broke.Blast(standing, new Crater(new Vector3(10f, 0.2f, 0f), 2.5f));
Check.That(coreBlast.Destroyed == 1 && standing.Count == 0, "a charge in the middle of a piece destroys it outright");

// Rebuilding where a remnant stands is refused; one rebuilt anyway (assisted or restored state) and
// blasted again replaces its remnant, so the set stays one remnant per piece and saves.
BuildPieceSet rebuilt = new();
RemnantSet rebroke = new();
Crater endCrater = new(new Vector3(1f, 1.25f, 0f), 0.9f);
rebuilt.Add(blastWall);
rebroke.Blast(rebuilt, endCrater);
Check.That(rebroke.InTheWay(blastWall) == 0 && rebroke.InTheWay(blastWall with { X = 40 }) < 0,
    "a piece rebuilt through a remnant is in its way; one clear of it is not");
rebuilt.Add(blastWall);
rebroke.Blast(rebuilt, endCrater);
PieceRemnant[] reloadedRemnants = remnantCodec.Decode(remnantCodec.Encode(rebroke.Snapshot()));
Check.That(rebroke.Count == 1 && reloadedRemnants.Length == 1
    && reloadedRemnants[0].Piece == blastWall && reloadedRemnants[0].Craters.SequenceEqual(rebroke.Remnants[0].Craters),
    $"a rebuilt piece blasted again leaves one remnant, which saves and restores ({rebroke.Count} remnants)");

PieceRemnant left = broke.Remnants[0];
(long lx0, long ly0, long lz0, long lx1, long ly1, long lz1) = left.Cells();
int solidCells = 0;
for (long x = lx0; x < lx1; x++) for (long y = ly0; y < ly1; y++) for (long z = lz0; z < lz1; z++) if (left.Solid(x, y, z)) solidCells++;
List<(Vector3 Centre, Vector3 Half)> leftBoxes = left.Boxes();
float cell = PieceRemnant.VoxelMetres * PieceRemnant.VoxelMetres * PieceRemnant.VoxelMetres;
float boxed = leftBoxes.Sum(box => box.Half.X * box.Half.Y * box.Half.Z * 8f);
Check.That(MathF.Abs(boxed - (solidCells * cell)) < 1e-3f && leftBoxes.Count < solidCells / 4,
    $"a remnant's boxes cover exactly its solid cells, merged ({leftBoxes.Count} boxes for {solidCells} cells)");
PieceRemnant shattered = left with { Craters = [new Crater(left.Piece.Anchor + new Vector3(0, 1.25f, 0), 3f)] };
Check.That(shattered.ShareLeft() < PieceRemnant.CollapseShare, "a remnant with almost nothing left would fall to pieces");

// --- support (#9733): what touches, back to a piece on the ground, stands -------------------------
PlacedPiece hutFloor = new(PieceKind.Floor, PieceMaterial.Planks, 0, 0, 0, 0);
PlacedPiece hutWall = PieceGeometry.Snap(hutFloor, PieceKind.Wall, PieceMaterial.Planks, new Vector3(0, 0.25f, 1f), -Vector3.UnitZ)!.Value;
PlacedPiece hutRoof = PieceGeometry.Snap(hutWall, PieceKind.Roof, PieceMaterial.Shingles, hutWall.Anchor + new Vector3(0, PieceCatalog.WallHeight, -0.1f), -Vector3.UnitZ)!.Value;
PlacedPiece floatingPost = new(PieceKind.Post, PieceMaterial.Timber, 40, 40, 40, 0);
List<IReadOnlyList<(Vector3 Centre, Vector3 Half)>> Nodes(params PlacedPiece[] standingPieces) =>
    [.. standingPieces.Select(piece => (IReadOnlyList<(Vector3, Vector3)>)PieceGeometry.Bounds(piece).ToList())];
bool[] hut = PieceSupport.Standing(Nodes(hutFloor, hutWall, hutRoof, floatingPost), index => index == 0);
Check.That(hut.SequenceEqual([true, true, true, false]),
    $"a floor on the ground holds the wall on it and the roof on the wall; a post touching nothing falls, stood {string.Join(",", hut)}");
bool[] noWall = PieceSupport.Standing(Nodes(hutFloor, hutRoof), index => index == 0);
Check.That(noWall.SequenceEqual([true, false]), "with the wall gone, nothing holds the roof up");
bool[] groundless = PieceSupport.Standing(Nodes(hutFloor, hutWall, hutRoof), _ => false);
Check.That(groundless.All(stood => !stood), "with the ground gone from under the floor, the whole hut falls");

// A charge that only bites a remnant can still take its last contact with what holds it up.
PlacedPiece raisedWall = new(PieceKind.Wall, PieceMaterial.Planks, 0, 1, 0, 0);
PlacedPiece underFloor = new(PieceKind.Floor, PieceMaterial.Planks, 0, 0, 0, 0);
RemnantSet footing = new();
footing.Restore([new PieceRemnant(raisedWall, [new Crater(new Vector3(-0.75f, 0.375f, 0f), 0.3f),
    new Crater(new Vector3(-0.25f, 0.375f, 0f), 0.3f), new Crater(new Vector3(0.25f, 0.375f, 0f), 0.3f)])]);
List<IReadOnlyList<(Vector3 Centre, Vector3 Half)>> FootingNodes() =>
    [PieceGeometry.Bounds(underFloor).ToList(), footing.Remnants[0].Boxes()];
Check.That(PieceSupport.Standing(FootingNodes(), index => index == 0).SequenceEqual([true, true]), "a wall remnant with one foot left on the floor stands");
PieceBlast lastFoot = footing.Blast(new BuildPieceSet(), new Crater(new Vector3(0.75f, 0.375f, 0f), 0.3f));
Check.That(lastFoot is { Destroyed: 0, Remnants: 0, Collapsed: 0 } && lastFoot.MovesSupport && footing.Count == 1,
    $"a charge that only bites a remnant still moves what holds work up, {lastFoot}");
Check.That(PieceSupport.Standing(FootingNodes(), index => index == 0).SequenceEqual([true, false]), "with its last foot gone, the remnant is held up by nothing");

WorldConditionsCodec conditionsCodec = new(identity);
Check.That(Throws(() => conditionsCodec.Encode(conditions with { DayFraction = 1.0 })), "a time past the end of the day cannot be saved");
Check.That(Throws(() => conditionsCodec.Encode(conditions with { Day = -1 })), "a day before the first cannot be saved");
Check.That(Throws(() => conditionsCodec.Encode(conditions with { Difficulty = (Difficulty)7 })), "an unknown difficulty cannot be saved");

InventoryCodec inventoryCodec = new(identity);
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([], [], [], tracks with { Satiety = SurvivalRules.MaximumSatiety + 1 }))), "a stomach past full cannot be saved");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([], [], [], tracks with { Breath = -1 }))), "negative air cannot be saved");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([], [], [], tracks with { Wetness = 1.5 })))
    && Throws(() => inventoryCodec.Encode(new CarriedItems([], [], [], tracks with { Chill = -0.1 }))),
    "wetness and chill past their range cannot be saved");
Check.That(Refuses(inventoryCodec, SaveEnvelope.Allocate(SaveManifest.PlayerInventory, identity, InventoryCodec.Bounds, count: 0)),
    "an inventory save without its survival track records must be refused");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([new SlotContents(5, ItemCatalog.Torch, 1), new SlotContents(2, ItemCatalog.Meat, 1)], [], []))),
    "slots out of order cannot be saved");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([new SlotContents(0, ItemCatalog.Meat, 0)], [], []))), "an empty stack is not carried");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([new SlotContents(InventorySlots.Count, ItemCatalog.Meat, 1)], [], []))), "a slot past the last cannot be saved");
byte[] unknownItem = inventoryCodec.Encode(carried);
BinaryPrimitives.WriteInt32LittleEndian(unknownItem.AsSpan(SaveEnvelope.HeaderBytes + sizeof(int)), 99);
Check.That(Refuses(inventoryCodec, unknownItem), "an unknown item code must be refused");
Check.That(inventoryCodec.Decode(inventoryCodec.Encode(new CarriedItems([], [], []))).Slots.Count == 0, "carrying nothing round-trips");

// Pack, equipment and the sled's goods in one record, partial-save atomicity, and capacity rules (#11804, #12503)
CarriedItems emptyGear = inventoryCodec.Decode(inventoryCodec.Encode(new CarriedItems([], [], [])));
Check.That(emptyGear.Worn.Count == 0 && emptyGear.Sled.Count == 0, "empty equipment and an empty sled round-trip");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([], [
        new EquippedItem(EquipmentSlot.Body, ItemCatalog.Coat),
        new EquippedItem(EquipmentSlot.Head, ItemCatalog.Hat),
    ], []))), "out-of-order equipment slots cannot be saved");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([], [new EquippedItem(EquipmentSlot.Head, ItemCatalog.Meat)], []))),
    "non-wearable items cannot be saved as equipped");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([], [new EquippedItem(EquipmentSlot.Body, ItemCatalog.Hat)], []))),
    "gear in the wrong equipment slot cannot be saved");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([new SlotContents(0, ItemCatalog.Coat, 2)], [], []))),
    "wearable gear exceeding MaxStack=1 cannot be saved");

Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([], [], [new ItemCount(ItemCatalog.Ration, ItemCatalog.SledLimit), new ItemCount(ItemCatalog.Torch, 1)]))),
    "a sled is never saved holding more than it carries");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([], [], [new ItemCount(ItemCatalog.Meat, 0)]))), "nothing of a kind is not on the sled");
Check.That(Throws(() => inventoryCodec.Encode(new CarriedItems([], [], [new ItemCount(ItemCatalog.Ration, 1), new ItemCount(ItemCatalog.Meat, 1)])))
    && Throws(() => inventoryCodec.Encode(new CarriedItems([], [], [new ItemCount(ItemCatalog.Meat, 1), new ItemCount(ItemCatalog.Meat, 1)]))),
    "the sled's kinds are saved in order, once each");

// Atomic transfer persistence boundary (#11804 R11804-2): pack + equipment live in one envelope under PlayerInventory
{
    CarriedItems preEquip = new([new SlotContents(0, ItemCatalog.Coat, 1)], [], []);
    CarriedItems postEquip = new([], [new EquippedItem(EquipmentSlot.Body, ItemCatalog.Coat)], []);
    byte[] preBytes = inventoryCodec.Encode(preEquip);
    byte[] postBytes = inventoryCodec.Encode(postEquip);
    // Truncated / partial write of the post-transfer envelope is refused cleanly rather than restoring half a transfer:
    Check.That(SaveRestore.Decide(true, postBytes[..^1], inventoryCodec).Outcome == SaveRestoreOutcome.Discarded,
        "a truncated post-transfer envelope must be refused");
    // Single-key atomic CAS: a refused stale-revision write leaves the complete pre-transfer envelope intact (no loss or duplication):
    byte[] committed = preBytes;
    ulong rev = 1;
    bool TryCommit(byte[] next, ulong expectedRev)
    {
        if (expectedRev != rev) return false;
        committed = next;
        rev++;
        return true;
    }
    Check.That(!TryCommit(postBytes, expectedRev: 0), "a stale-revision atomic write must be refused");
    CarriedItems reopenedPre = inventoryCodec.Decode(committed);
    Check.That(reopenedPre.Slots.SequenceEqual(preEquip.Slots) && reopenedPre.Worn.Count == 0,
        "after a refused write, reopening yields the complete pre-transfer state with zero lost or duplicated gear");
    Check.That(TryCommit(postBytes, expectedRev: rev), "a matching-revision atomic write commits cleanly");
    CarriedItems reopenedPost = inventoryCodec.Decode(committed);
    Check.That(reopenedPost.Slots.Count == 0 && reopenedPost.Worn.SequenceEqual(postEquip.Worn),
        "after a committed write, reopening yields the complete post-transfer state atomically");
}

Check.That(ItemCatalog.All.Where(item => item.Gear is not null).All(item => item.MaxStack == ItemCatalog.EquipmentStackMaximum),
    "gear is one to a slot, so what was worn can go where the new piece came from");

// Capacity-checked equip & unequip target planning (#11804 R11804-1)
SlotContents[] fullCarryPack = [new(0, ItemCatalog.Meat, 99), new(1, ItemCatalog.Cloth, 18), new(2, ItemCatalog.Lantern, 1), new(3, ItemCatalog.Hatchet, 1)]; // 99+18+1+2 = 120/120
IReadOnlyList<int> bladeUnequipAtCap = InventorySlots.PlanUnequipTargets(fullCarryPack, ItemCatalog.CarryLimit, EquipmentSlot.MainHand, ItemCatalog.Blade);
Check.That(bladeUnequipAtCap.SequenceEqual([3]),
    $"at 120/120 carry, Blade (cost 2) cannot unequip into empty slots but can swap with equal-cost Hatchet in slot 3; got [{string.Join(",", bladeUnequipAtCap)}]");
Dictionary<EquipmentSlot, CatalogItem> wearingBuckler = new() { [EquipmentSlot.OffHand] = ItemCatalog.Buckler };
Check.That(!InventorySlots.CanEquip(wearingBuckler, ItemCatalog.CarryLimit, fullCarryPack[2]),
    "at 120/120 carry, swapping carried Lantern (cost 1) for worn Buckler (cost 2) exceeds capacity and must not be marked valid");
IReadOnlyList<int> bucklerUnequipAtCap = InventorySlots.PlanUnequipTargets(fullCarryPack, ItemCatalog.CarryLimit, EquipmentSlot.OffHand, ItemCatalog.Buckler);
Check.That(bucklerUnequipAtCap.Count == 0,
    "at 120/120 carry, worn Buckler (cost 2) cannot unequip into empty cells or swap onto cheaper Lantern (cost 1)");
Dictionary<EquipmentSlot, CatalogItem> wearingLantern = new() { [EquipmentSlot.OffHand] = ItemCatalog.Lantern };
SlotContents[] packWithBuckler = [new(0, ItemCatalog.Meat, 99), new(1, ItemCatalog.Cloth, 19), new(2, ItemCatalog.Buckler, 1)]; // 99+19+2 = 120/120
Check.That(InventorySlots.CanEquip(wearingLantern, ItemCatalog.CarryLimit, packWithBuckler[2]),
    "at 120/120 carry, swapping carried Buckler (cost 2) for worn Lantern (cost 1) reduces load and must be valid");

EquipmentTotals fullKit = EquipmentTotals.From([ItemCatalog.Hat, ItemCatalog.Coat, ItemCatalog.Gloves, ItemCatalog.Boots, ItemCatalog.Spear, ItemCatalog.Buckler]);
Check.That(fullKit.Armour == 18 && fullKit.GuardBonus == 6 && fullKit.MainHandWeaponId == "spear",
    $"full frontier kit must sum armour=18, guard=6, weapon=spear (got armour={fullKit.Armour}, guard={fullKit.GuardBonus}, weapon={fullKit.MainHandWeaponId})");
Check.That(fullKit.Warmth is > 0.65 and <= EquipmentTotals.MaximumWeatherProtection
    && fullKit.Waterproof is > 0.70 and <= EquipmentTotals.MaximumWeatherProtection,
    "weather protection sums and caps cleanly at MaximumWeatherProtection");
CharacterSheet unarmoured = CharacterSheet.Starting;
CharacterSheet armoured = CharacterSheet.Starting with { ArmourPoints = fullKit.Armour, GuardBonus = fullKit.GuardBonus };
Check.That(armoured.Defence.Armour.Points == 18 && armoured.Defence.Evasion == unarmoured.Defence.Evasion + 6,
    "CharacterSheet.Defence must include equipped armour and guard bonus");
Check.That(ArmourRules.Reduce(20, DamageType.Cutting, armoured.Defence.Armour) < ArmourRules.Reduce(20, DamageType.Cutting, unarmoured.Defence.Armour),
    "equipped armour must reduce incoming cutting damage");

// Slots: a pickup is left whole when the slots have no space for all of it; a move goes
// into an empty slot, merges onto its kind up to a full stack, or swaps a whole stack with another kind.
SlotContents[] held = [new(0, ItemCatalog.Meat, 98), new(4, ItemCatalog.Meat, 2), new(10, ItemCatalog.Oil, 5)];
SlotContents[] nearlyFull = [.. Enumerable.Range(0, InventorySlots.Count - 1).Select(slot => new SlotContents(slot, ItemCatalog.Claw, 98))];
Check.That(InventorySlots.HaveSpace(nearlyFull, new ItemCount(ItemCatalog.Claw, 35 + 99)) && !InventorySlots.HaveSpace(nearlyFull, new ItemCount(ItemCatalog.Claw, 35 + 100)),
    "a kind has the space on its own stacks and in the empty slots");
Check.That(InventorySlots.HaveSpace(nearlyFull, new ItemCount(ItemCatalog.Claw, 35), new ItemCount(ItemCatalog.Hide, 99))
    && !InventorySlots.HaveSpace(nearlyFull, new ItemCount(ItemCatalog.Claw, 36), new ItemCount(ItemCatalog.Hide, 1)),
    "and shares the empty slots with the others that come with it");
SlotPlan intoEmpty = InventorySlots.PlanMove(held, 10, 20, 2);
Check.That(intoEmpty.Refusal is null && intoEmpty.Given.SequenceEqual([new SlotChange(20, ItemCatalog.Oil, 2)]), "part of a stack can move into an empty slot");
SlotPlan merge = InventorySlots.PlanMove(held, 4, 0, 0);
Check.That(merge.Refusal is null && merge.Given.SequenceEqual([new SlotChange(0, ItemCatalog.Meat, 1)]), "a merge moves only what the stack has room for");
SlotPlan swap = InventorySlots.PlanMove(held, 10, 4, 0);
Check.That(swap.Refusal is null && swap.Given.SequenceEqual([new SlotChange(4, ItemCatalog.Oil, 5), new SlotChange(10, ItemCatalog.Meat, 2)]), "whole stacks of different kinds swap");
Check.That(InventorySlots.PlanMove(held, 10, 4, 1).Refusal is not null, "part of a stack cannot swap");
Check.That(InventorySlots.PlanMove(held, 7, 3, 0).Refusal is not null && InventorySlots.PlanMove(held, 0, 0, 0).Refusal is not null
    && InventorySlots.PlanMove(held, 0, InventorySlots.Count, 0).Refusal is not null,
    "an empty source, the same slot and a slot past the last are refused");

// --- block entities: identities are per session, meaning survives -------------------------------
BlockEntityIndex reloaded = new();
long before = reloaded.Revision;
reloaded.Restore(entityCodec.Decode(entityCodec.Encode(index.Snapshot())));
Check.That(reloaded.Revision != before, "a restore counts as a change");
Check.That(reloaded.Count == 3 && reloaded.TryFind(new VoxelAddress(-4, 12, 7), out BlockEntity door)
    && door.Kind == BlockEntityKind.Door && door.State == 1, "a door must come back in its cell with its state");
Check.That(reloaded.All.Select(entity => entity.Id).SequenceEqual([1, 2, 3]), "restored entities get fresh identities in cell order");
long placed = reloaded.Revision;
reloaded.SetState(new VoxelAddress(-4, 12, 7), 0);
Check.That(reloaded.Revision == placed + 1, "changing an entity's state counts as a change");
Check.That(reloaded.Break(new VoxelAddress(0, 0, 0)) is false && reloaded.Revision == placed + 1, "breaking an empty cell changes nothing");

// --- discovery ticks continue across sessions -----------------------------------------------------
DiscoveryState fresh = new(Seed);
Check.That(fresh.ResumeTick == 0, "an empty journal starts at tick zero");
DiscoveryState continued = new(Seed);
continued.Restore(journal);
Check.That(continued.ResumeTick == 41, $"a restored journal resumes after its latest tick, not at {continued.ResumeTick}");

Console.WriteLine($"Save checks: {SaveManifest.All.Count} manifest keys, each codec's round trip and tamper matrix, the restore rule, "
    + "the overlay's unchanged layout, block-entity reload, and journal ticks resuming across sessions.");

// Survival harm episode boundaries (#11785 R11785-18, R11785-19)
SurvivalHarmTracker harmTracker = default;
SurvivalState starvingState = SurvivalState.Fresh with { Satiety = 0d };
for (int tick = 0; tick < 40; tick++)
{
    harmTracker.ObserveRecovery(starvingState, WeatherExposure.None);
    harmTracker.RecordHit(SurvivalHarm.Starving);
}
Check.That(harmTracker.Sequence == 1 && harmTracker.LastHarm == SurvivalHarm.Starving,
    "continuous starving ticks in one episode emit a single harm outcome sequence");
harmTracker.ObserveRecovery(SurvivalRules.Eat(starvingState, 20d), WeatherExposure.None);
harmTracker.RecordHit(SurvivalHarm.Starving);
Check.That(harmTracker.Sequence == 2, "a new starving episode after eating increments harm sequence");

SurvivalState drowningState = SurvivalState.Fresh with { Breath = 0d };
harmTracker.ObserveRecovery(drowningState, WeatherExposure.None);
harmTracker.RecordHit(SurvivalHarm.Drowning);
long firstDrownSeq = harmTracker.Sequence;
harmTracker.ObserveRecovery(drowningState, WeatherExposure.None);
harmTracker.RecordHit(SurvivalHarm.Drowning);
Check.That(harmTracker.Sequence == firstDrownSeq, "continuous drowning ticks share one episode sequence");
harmTracker.ObserveRecovery(SurvivalState.Fresh, WeatherExposure.None);
harmTracker.RecordHit(SurvivalHarm.Drowning);
Check.That(harmTracker.Sequence == firstDrownSeq + 1, "a second drowning episode after recovering breath increments harm sequence");

// Weather exposure episode: repeated hits in open storm share one episode; taking shelter under a roof ends it so re-exposure gets a new sequence (#11785 R11785-20).
WeatherExposure openStorm = new(Wetting: 0.5, Chill: 0.4, Harm: 6.0, Sheltered: false);
WeatherExposure shelteredStorm = new(Wetting: 0.5, Chill: 0.4, Harm: 6.0, Sheltered: true);
harmTracker.ObserveRecovery(SurvivalState.Fresh, openStorm);
harmTracker.RecordHit(SurvivalHarm.Exposure);
long firstExposureSeq = harmTracker.Sequence;
harmTracker.ObserveRecovery(SurvivalState.Fresh, openStorm);
harmTracker.RecordHit(SurvivalHarm.Exposure);
Check.That(harmTracker.Sequence == firstExposureSeq, "uninterrupted storm hits share one exposure episode");
harmTracker.ObserveRecovery(SurvivalState.Fresh, shelteredStorm);
harmTracker.ObserveRecovery(SurvivalState.Fresh, openStorm);
harmTracker.RecordHit(SurvivalHarm.Exposure);
Check.That(harmTracker.Sequence == firstExposureSeq + 1, "taking shelter ends the exposure episode so re-entering the storm increments harm sequence");

harmTracker.Reset();
Check.That(harmTracker.Sequence == 0 && harmTracker.LastHarm == SurvivalHarm.None, "Reset clears harm sequence and cause");

Check.Section("FightingStateCodec rejects invalid HeldHandsState bounds (#13194)", () =>
{
    FightingStateCodec fightCodec = new(identity);
    Check.That(Throws(() => fightCodec.Encode(FightingSaveSnapshot.Empty with
    {
        PlayerHands = new HeldHandsState(new HeldHandState("blade", "blade", Lowered: 1.5f), default),
    })), "FightingStateCodec refuses Lowered > 1");
    Check.That(Throws(() => fightCodec.Encode(FightingSaveSnapshot.Empty with
    {
        PlayerHands = new HeldHandsState(new HeldHandState("blade", "blade", Phase: (HeldPhase)99), default),
    })), "FightingStateCodec refuses unknown HeldPhase");
    Check.That(Throws(() => fightCodec.Encode(FightingSaveSnapshot.Empty with
    {
        PlayerHands = new HeldHandsState(new HeldHandState("blade", "blade", WorkNeeds: (Hands)0x80), default),
    })), "FightingStateCodec refuses invalid WorkNeeds bits");
    Check.That(Throws(() => fightCodec.Encode(FightingSaveSnapshot.Empty with
    {
        PlayerHands = new HeldHandsState(new HeldHandState("blade", "blade", RegripLeft: -0.05f), default),
    })), "FightingStateCodec refuses negative RegripLeft");
    Check.That(Throws(() => fightCodec.Encode(FightingSaveSnapshot.Empty with
    {
        PlayerDoing = new DoingState { PushTakes = -0.1f },
    })), "FightingStateCodec refuses negative DoingState.PushTakes (#13243)");
    Check.That(Throws(() => fightCodec.Encode(FightingSaveSnapshot.Empty with
    {
        PlayerDoing = new DoingState { Fallen = -0.5f },
    })), "FightingStateCodec refuses negative DoingState.Fallen (#13243)");
    Check.That(Throws(() => fightCodec.Encode(FightingSaveSnapshot.Empty with
    {
        PlayerDoing = new DoingState { PushWhole = new Vector3(float.NaN, 0f, 0f) },
    })), "FightingStateCodec refuses non-finite DoingState.PushWhole (#13243)");
    Check.That(Throws(() => fightCodec.Encode(FightingSaveSnapshot.Empty with
    {
        Strikes = new StrikesState(1UL,
        [
            new UnderWayState(new ActorId(1UL))
            {
                Up = new UpheldState(null, 0.2f, 1, Vector3.UnitZ, 3f, [], []) { Turn = -1 },
            },
        ], []),
    })), "FightingStateCodec refuses negative UpheldState.Turn (#13243)");
});

// RoadTravelCodec fail-closed semantic validation (#13196)
RoadTravelCodec roadCodec = new(identity);
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with { Fatigue = double.NaN };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses non-finite fatigue");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    Spot at = new("land", Vector3.Zero);
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        Meeting = new MeetingOffer("w1", "contact", 10.0, "caravan", at, at, at, "hi") { OtherActor = new ActorId(5UL) },
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses an open MeetingOffer without an active TravelState");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with { WalkLoadMultiplier = 0d };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses non-positive WalkLoadMultiplier");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        Watches = [new SavedRangeWatch("w1", "j1", "j1", null, 20d, 10d, "contact", 2d, false, "trader", true)],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses SavedRangeWatch with ExitRange < Range");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    SavedRangeWatch dup = new("w1", "j1", "j1", null, 20d, 30d, "contact", 2d, false, "trader", true);
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with { Watches = [dup, dup] };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses duplicate SavedRangeWatch ids");

// ItemHistoriesCodec fail-closed semantic validation (#13247)
ItemHistoriesCodec histCodec = new(identity);
Check.That(Throws(() => histCodec.Encode(new ItemHistoriesSnapshot(
    [new History("dup", [new Happened("given", 10d)]), new History("dup", [new Happened("given", 20d)])], []))),
    "ItemHistoriesCodec refuses duplicate history names");
Check.That(Throws(() => histCodec.Encode(new ItemHistoriesSnapshot(
    [new History("empty", [])], []))),
    "ItemHistoriesCodec refuses history with zero lines");
Check.That(Throws(() => histCodec.Encode(new ItemHistoriesSnapshot(
    [new History("nan", [new Happened("given", double.NaN)])], []))),
    "ItemHistoriesCodec refuses non-finite Happened timestamp");
Check.That(Throws(() => histCodec.Encode(new ItemHistoriesSnapshot(
    [], [new SavedFollowedBinding("bad-item", FollowedBindingLocation.PackSlot, "", 0, 999_999, false)]))),
    "ItemHistoriesCodec refuses unknown item code");
Check.That(Throws(() => histCodec.Encode(new ItemHistoriesSnapshot(
    [], [new SavedFollowedBinding("bad-slot", FollowedBindingLocation.PackSlot, "", -1, ItemCatalog.MapCase.Code, false)]))),
    "ItemHistoriesCodec refuses invalid pack slot");
Check.That(Throws(() => histCodec.Encode(new ItemHistoriesSnapshot(
    [], [new SavedFollowedBinding("bad-worn-unique", FollowedBindingLocation.WornSlot, "worn", -1, ItemCatalog.MapCase.Code, true)]))),
    "ItemHistoriesCodec refuses invalid worn slot -1 on unique binding (#13247 R13247-1)");
{
    ItemHistoriesSnapshot wornUniqueSnap = new(
        [new History("worn-case", [new Happened(Became.MadeInto, 42d)])],
        [new SavedFollowedBinding("worn-case", FollowedBindingLocation.WornSlot, "worn", (int)EquipmentSlot.OffHand, ItemCatalog.MapCase.Code, true)]);
    ItemHistoriesSnapshot wornUniqueBack = histCodec.Decode(histCodec.Encode(wornUniqueSnap));
    Check.That(wornUniqueBack.Bindings.Count == 1
        && wornUniqueBack.Bindings[0].Location == FollowedBindingLocation.WornSlot
        && wornUniqueBack.Bindings[0].SlotIndex == (int)EquipmentSlot.OffHand
        && wornUniqueBack.Bindings[0].IsUnique,
        "ItemHistoriesCodec round-trips unique WornSlot binding with preserved equipment slot (#13247 R13247-1)");
}
Check.That(Throws(() => histCodec.Encode(new ItemHistoriesSnapshot(
    [], [new SavedFollowedBinding("missing-cid", FollowedBindingLocation.WorldContainer, "", -1, ItemCatalog.MapCase.Code, false)]))),
    "ItemHistoriesCodec refuses missing container id on WorldContainer binding");

// QuestsCodec fail-closed semantic validation (#13247)
QuestsCodec questsCodec = new(identity);
Check.That(Throws(() => questsCodec.Encode(new QuestsSaveSnapshot(
    new ClockState(double.NaN), new QuestsState(0, []), [], []))),
    "QuestsCodec refuses non-finite clock timestamp");
Check.That(Throws(() => questsCodec.Encode(new QuestsSaveSnapshot(
    new ClockState(10d), new QuestsState(-1, []), [], []))),
    "QuestsCodec refuses negative Taken count");
Check.That(Throws(() => questsCodec.Encode(new QuestsSaveSnapshot(
    new ClockState(10d),
    new QuestsState(2, [new QuestState("dup, 1", "k", 1d), new QuestState("dup, 1", "k", 2d)]), [], []))),
    "QuestsCodec refuses duplicate quest names");
Check.That(Throws(() => questsCodec.Encode(new QuestsSaveSnapshot(
    new ClockState(10d), new QuestsState(0, []),
    [new FrontierAskState("q, 1", "town:A", "A", "inn", "Host", "town:B", "B", "dispatch", -5d, false)], []))),
    "QuestsCodec refuses negative deadline");
Check.That(Throws(() => questsCodec.Encode(new QuestsSaveSnapshot(
    new ClockState(10d), new QuestsState(0, []), [],
    [new FrontierAskNote("n1", "q, 1", "H", "S", 1d, "B", false), new FrontierAskNote("n1", "q, 1", "H", "S", 2d, "B", true)]))),
    "QuestsCodec refuses duplicate note ids");
Check.That(Throws(() => questsCodec.Encode(new QuestsSaveSnapshot(
    new ClockState(10d),
    new QuestsState(1, [new QuestState("q, 1", "k", 1d) { Asker = "   " }]), [], []))),
    "QuestsCodec refuses blank QuestState.Asker (#13263)");
Check.That(Throws(() => questsCodec.Encode(new QuestsSaveSnapshot(
    new ClockState(10d),
    new QuestsState(1, [new QuestState("q, 1", "k", 1d) { Answer = (QuestAnswer)99 }]), [], []))),
    "QuestsCodec refuses unknown QuestState.Answer (#13263)");
Check.That(Throws(() => questsCodec.Encode(new QuestsSaveSnapshot(
    new ClockState(10d),
    new QuestsState(1, [new QuestState("q, 1", "k", 1d) { AskedAt = double.NaN }]), [], []))),
    "QuestsCodec refuses non-finite QuestState.AskedAt (#13263)");
Check.That(Throws(() => questsCodec.Encode(new QuestsSaveSnapshot(
    new ClockState(10d),
    new QuestsState(1, [new QuestState("q, 1", "k", 1d) { AnsweredAt = double.PositiveInfinity }]), [], []))),
    "QuestsCodec refuses non-finite QuestState.AnsweredAt (#13265)");

// FightingStateCodec fail-closed semantic validation for ThreatState turn-wait fields (#13263)
FightingStateCodec fightingCodec = new(identity);
Check.That(Throws(() => fightingCodec.Encode(FightingSaveSnapshot.Empty with
{
    StrikesPlayerPressure = new PressureState(0.5f, [new ThreatOf(new ActorId(9UL), new ThreatState { SinceKnown = 0.2f, WantsTurn = true, Waited = -0.1f })]),
})), "FightingStateCodec refuses negative ThreatState.Waited in StrikesPlayerPressure (#13263)");
Check.That(Throws(() => fightingCodec.Encode(FightingSaveSnapshot.Empty with
{
    ActorThreats = [new ThreatOf(new ActorId(9UL), new ThreatState { SinceKnown = 0.2f, SinceAsked = float.NaN })],
})), "FightingStateCodec refuses non-finite ThreatState.SinceAsked in ActorThreats (#13263)");

// RoadTravelCodec fail-closed semantic validation for JourneyState.Across (#13263)
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        Journeys = [new JourneyState("j1", "r1", 10d, 100d, 5d, 0, [new ActorId(1UL)]) { Across = new Across("   ", 50d) }],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses blank JourneyState.Across.What (#13263)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        Journeys = [new JourneyState("j1", "r1", 10d, 100d, 5d, 0, [new ActorId(1UL)]) { Across = new Across("fallen-pine", -5d) }],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses negative JourneyState.Across.Metres (#13263)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        Obstructions = [new SavedRoadObstruction("   ", "wayfarer-road:0", 12d)],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses blank SavedRoadObstruction.What (#13265)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        Obstructions = [new SavedRoadObstruction("timber-1", "wayfarer-road:0:rev", 12d)],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses :rev road inside SavedRoadObstruction (#13265)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        Obstructions = [new SavedRoadObstruction("timber-1", "wayfarer-road:0", -1d)],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses negative SavedRoadObstruction.Metres (#13265)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    SavedRoadObstruction dup = new("timber-1", "wayfarer-road:0", 15d);
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with { Obstructions = [dup, dup] };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses duplicate SavedRoadObstruction ids (#13265)");

// RoadTravelCodec fail-closed semantic validation for RoadSightings & FieldRoadState (#13245)
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    SightingWatchState dup = new("player->w1", true, false, 10.0);
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with { SightingStates = [dup, dup] };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses duplicate SightingWatchState ids (#13245)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        SightingStates = [new SightingWatchState("player->w1", true, false, LastCheckedAt: double.NaN)],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses non-finite SightingWatchState.LastCheckedAt (#13245)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        SightingWatches = [new SavedSightingWatch("sw1", "r1", "player", "w1", CheckEvery: 0d, "w1", "player")],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses non-positive SavedSightingWatch.CheckEvery (#13245)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        TraceWatches = [new SavedTraceWatch("tw1", "tr1", "player", 10d, "player", new Spot("land", Vector3.Zero), Range: 20d, ExitRange: 10d)],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses SavedTraceWatch with ExitRange < Range (#13245)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        FieldRoads = [new FieldRoadState("field:bad", "land", [new FieldPoint(0f, 0f, 0f)], [])],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses FieldRoadState with fewer than 2 points (#13245)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with
    {
        FieldRoads = [new FieldRoadState("field:bad", "land", [new FieldPoint(float.NaN, 0f, 0f), new FieldPoint(10f, 0f, 0f)], [])],
    };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses FieldRoadState with non-finite coordinates (#13245)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with { KnownClosedAreas = [0UL] };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses zero KnownClosedAreas id (#13245)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    SavedRoadDefinition revPerm = new(
        "wayfarer-road:0:rev",
        "land",
        [new Vector3(0f, 0f, 0f), new Vector3(100f, 0f, 0f)],
        [],
        new RoadProfile("wayfarer-road:0:rev", LegMode.Walk, false, false, false, [new RoadSegmentPace(0d, 100d, 4d, LegMode.Walk)]));
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with { PermanentRoads = [revPerm] };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses patrol reversal :rev inside PermanentRoads (#13245 R13245-2)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    SavedRoadDefinition perm = new(
        "wayfarer-road:0",
        "land",
        [new Vector3(0f, 0f, 0f), new Vector3(100f, 0f, 0f)],
        [],
        new RoadProfile("wayfarer-road:0", LegMode.Walk, false, false, false, [new RoadSegmentPace(0d, 100d, 10d, LegMode.Walk)]));
    RoadTravelSaveSnapshot bad = RoadTravelSaveSnapshot.Empty with { PermanentRoads = [perm, perm] };
    roadCodec.Encode(in bad, w);
}), "RoadTravelCodec refuses duplicate PermanentRoads names (#13245 R13245-2)");

// CarryStateCodec & WorldThingsCodec fail-closed semantic validation (#13267)
CarryStateCodec carryCodec = new(identity);
CarriedObjectState validSettled = new(
    Id: "crate:1",
    Spot: new Spot("overworld", new Vector3(1f, 2f, 3f), 0f),
    Rotation: Quaternion.Identity,
    Phase: CarryPhase.Settled,
    Carrier: null,
    OccupiedHands: Hands.None,
    LinearVelocity: Vector3.Zero,
    AngularVelocity: Vector3.Zero,
    SupportId: null,
    LastSafeSpot: new Spot("overworld", new Vector3(1f, 2f, 3f), 0f),
    ThrownBy: null,
    LiftedFrom: null,
    ImpactCooldown: 0f,
    LastImpactTarget: null,
    ThrowGrace: 0f);
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 0UL, Objects: [validSettled]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses NextImpactId == 0 (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled, validSettled]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses duplicate object ids (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled with { Id = "   " }]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses blank object id (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled with { Rotation = default }]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses zero-length quaternion (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled with { LinearVelocity = new Vector3(float.NaN, 0f, 0f) }]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses non-finite velocity (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled with { Phase = CarryPhase.Held, Carrier = null, OccupiedHands = Hands.Both, LiftedFrom = validSettled.Spot }]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses Held phase without Carrier (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled with { Phase = CarryPhase.Held, Carrier = new ActorId(1UL), OccupiedHands = Hands.None, LiftedFrom = validSettled.Spot }]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses Held phase with Hands.None (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled with { Phase = CarryPhase.Settled, LiftedFrom = validSettled.Spot }]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses non-Held phase carrying LiftedFrom (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled with { Phase = CarryPhase.Settled, Carrier = new ActorId(1UL) }]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses non-Held phase carrying a Carrier (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled with { SupportId = validSettled.Id }]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses self-SupportId (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled with { ImpactCooldown = -0.5f }]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses negative ImpactCooldown (#13267)");
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    CarryState bad = new(NextImpactId: 1UL, Objects: [validSettled with { ThrowGrace = -0.1f }]);
    carryCodec.Encode(in bad, w);
}), "CarryStateCodec refuses negative ThrowGrace (#13267)");

WorldThingsCodec thingsCodec = new(identity);
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    WorldThingsSnapshot bad = new(1L, [], [new SavedContainerThing("crate:bad-owner", WorldContainerKind.SupplyCrate, 0d, 0d, 0d, 0f, true, [], OwnerGroup: "   ")]);
    thingsCodec.Encode(in bad, w);
}), "WorldThingsCodec refuses whitespace-only OwnerGroup (#13267)");

// Fail-closed CarriedOff key validation & round-trip checks (#13273).
string[] badCarriedOffKeys =
[
    "",
    "   ",
    "12345",
    "0:crate:dock-1",
    "abc:crate:dock-1",
    "1:",
    "1:   ",
    "1: crate:dock-1",
    " 1:crate:dock-1",
    "1:" + new string('x', 80),
];
foreach (string badKey in badCarriedOffKeys)
{
    Check.That(Throws(() =>
    {
        ArrayBufferWriter<byte> w = new();
        WorldThingsSnapshot bad = new(1L, [], [], [badKey]);
        thingsCodec.Encode(in bad, w);
    }), $"WorldThingsCodec refuses invalid CarriedOff key '{badKey}' (#13273)");
}
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    WorldThingsSnapshot bad = new(1L, [], [], ["1:crate:dock-1", "1:crate:dock-1"]);
    thingsCodec.Encode(in bad, w);
}), "WorldThingsCodec refuses duplicate CarriedOff keys (#13273)");

// Verify WorldThingsCodec Decode also fails closed on a tampered CarriedOff record flags byte.
{
    WorldThingsSnapshot goodCarried = new(1L, [], [], ["7:crate:dock-1"]);
    ArrayBufferWriter<byte> goodWriter = new();
    thingsCodec.Encode(in goodCarried, goodWriter);
    byte[] goodBytes = goodWriter.WrittenSpan.ToArray();
    WorldThingsSnapshot decodedGood = thingsCodec.Decode(goodBytes);
    Check.That((decodedGood.CarriedOff ?? []).SequenceEqual(["7:crate:dock-1"]),
        "WorldThingsCodec round-trips single CarriedOff key cleanly (#13273)");
    byte[] badFlagBytes = [.. goodBytes];
    // Record 0 is Meta (80 B), Record 1 is CarriedOff (80 B); byte 1 of CarriedOff record is Flags (must be 0).
    int flagsOffset = SaveEnvelope.HeaderBytes + WorldThingsCodec.RecordBytes + 1;
    badFlagBytes[flagsOffset] = 1;
    Check.That(Refuses(thingsCodec, badFlagBytes),
        "WorldThingsCodec Decode refuses mutated CarriedOff record flags byte (#13273)");
}

// Fail-closed SeededTowns validation & round-trip checks (#13273 R13273-2).
string[] badSeededTownKeys =
[
    "",
    "   ",
    " town:Port Lee",
    "town:Port Lee ",
    new string('t', 80),
];
foreach (string badTown in badSeededTownKeys)
{
    Check.That(Throws(() =>
    {
        ArrayBufferWriter<byte> w = new();
        WorldThingsSnapshot bad = new(1L, [], [], [], [badTown]);
        thingsCodec.Encode(in bad, w);
    }), $"WorldThingsCodec refuses invalid SeededTowns key '{badTown}' (#13273 R13273-2)");
}
Check.That(Throws(() =>
{
    ArrayBufferWriter<byte> w = new();
    WorldThingsSnapshot bad = new(1L, [], [], [], ["town:Port Lee", "town:Port Lee"]);
    thingsCodec.Encode(in bad, w);
}), "WorldThingsCodec refuses duplicate SeededTowns keys (#13273 R13273-2)");
{
    WorldThingsSnapshot goodSeeded = new(1L, [], [], [], ["town:Port Lee"]);
    ArrayBufferWriter<byte> goodWriter = new();
    thingsCodec.Encode(in goodSeeded, goodWriter);
    byte[] goodBytes = goodWriter.WrittenSpan.ToArray();
    WorldThingsSnapshot decodedGood = thingsCodec.Decode(goodBytes);
    Check.That((decodedGood.SeededTowns ?? []).SequenceEqual(["town:Port Lee"]),
        "WorldThingsCodec round-trips SeededTowns key cleanly (#13273 R13273-2)");
    byte[] badFlagBytes = [.. goodBytes];
    int flagsOffset = SaveEnvelope.HeaderBytes + WorldThingsCodec.RecordBytes + 1;
    badFlagBytes[flagsOffset] = 1;
    Check.That(Refuses(thingsCodec, badFlagBytes),
        "WorldThingsCodec Decode refuses mutated SeededTowns record flags byte (#13273 R13273-2)");
}

// --- PlayerLocations codec fail-closed validation & nested return stack round-trip (#13416) --------
{
    LocationStateCodec locCodec = new(identity);
    Check.That(Throws(() =>
    {
        LocationState dup = new(
        [
            new ReturnEntry("dungeon:a", new Spot("land", Vector3.Zero)),
            new ReturnEntry("dungeon:a", new Spot("land", Vector3.One)),
        ]);
        ArrayBufferWriter<byte> w = new();
        locCodec.Encode(in dup, w);
    }), "LocationStateCodec refuses duplicate apart-place return entries (#13416)");

    Check.That(Throws(() =>
    {
        LocationState blank = new([new ReturnEntry(" ", new Spot("land", Vector3.Zero))]);
        ArrayBufferWriter<byte> w = new();
        locCodec.Encode(in blank, w);
    }), "LocationStateCodec refuses blank ApartPlace (#13416)");

    Check.That(Throws(() =>
    {
        LocationState nanFeet = new([new ReturnEntry("dungeon:a", new Spot("land", new Vector3(float.NaN, 0f, 0f)))]);
        ArrayBufferWriter<byte> w = new();
        locCodec.Encode(in nanFeet, w);
    }), "LocationStateCodec refuses non-finite return coordinates (#13416)");

    Check.That(Throws(() =>
    {
        LocationState zeroTurn = new([new ReturnEntry("dungeon:a", new Spot("land", Vector3.Zero, default(Quaternion)))]);
        ArrayBufferWriter<byte> w = new();
        locCodec.Encode(in zeroTurn, w);
    }), "LocationStateCodec refuses zero-length return quaternion (#13416)");

    LocationState empty = new([]);
    ArrayBufferWriter<byte> emptyWriter = new();
    locCodec.Encode(in empty, emptyWriter);
    LocationState decodedEmpty = locCodec.Decode(emptyWriter.WrittenSpan);
    Check.That(decodedEmpty.Returns.Count == 0, "LocationStateCodec round-trips empty LocationState cleanly (#13416)");
}

// --- UseBridgeStateCodec fail-closed validation & StateSnapshot round-trip fixtures (#13417) ------
{
    UseBridgeStateCodec bridgeCodec = new(identity);
    PendingUseState validPending = new(
        Id: 3L,
        Who: new ActorId(11UL),
        Thing: "stall:harbour",
        Verb: "take",
        Words: "Steal (Port Provisioner)",
        Minded: true,
        Into: 0.25f,
        Takes: 0.5f,
        Where: new Vector3(0.5f, 1.0f, -1.5f),
        Item: "ration",
        Many: 4UL,
        Stack: "stack.1",
        LotIndex: 0,
        SameKindCount: 1);

    Check.That(Throws(() =>
    {
        ArrayBufferWriter<byte> w = new();
        UseBridgeState bad = new(-1L, []);
        bridgeCodec.Encode(in bad, w);
    }), "UseBridgeStateCodec refuses negative NextId (#13417)");
    Check.That(Throws(() =>
    {
        ArrayBufferWriter<byte> w = new();
        UseBridgeState bad = new(3L, [validPending, validPending]);
        bridgeCodec.Encode(in bad, w);
    }), "UseBridgeStateCodec refuses duplicate pending use ids (#13417)");
    Check.That(Throws(() =>
    {
        ArrayBufferWriter<byte> w = new();
        UseBridgeState bad = new(3L, [validPending with { Id = 0L }]);
        bridgeCodec.Encode(in bad, w);
    }), "UseBridgeStateCodec refuses non-positive pending use id (#13417)");
    Check.That(Throws(() =>
    {
        ArrayBufferWriter<byte> w = new();
        UseBridgeState bad = new(3L, [validPending with { Who = default }]);
        bridgeCodec.Encode(in bad, w);
    }), "UseBridgeStateCodec refuses zero ActorId (#13417)");
    Check.That(Throws(() =>
    {
        ArrayBufferWriter<byte> w = new();
        UseBridgeState bad = new(3L, [validPending with { Thing = "  " }]);
        bridgeCodec.Encode(in bad, w);
    }), "UseBridgeStateCodec refuses blank Thing (#13417)");
    Check.That(Throws(() =>
    {
        ArrayBufferWriter<byte> w = new();
        UseBridgeState bad = new(3L, [validPending with { Into = 0.75f, Takes = 0.5f }]);
        bridgeCodec.Encode(in bad, w);
    }), "UseBridgeStateCodec refuses Into > Takes (#13417)");
    Check.That(Throws(() =>
    {
        ArrayBufferWriter<byte> w = new();
        UseBridgeState bad = new(3L, [validPending with { Where = new Vector3(float.NaN, 0f, 0f) }]);
        bridgeCodec.Encode(in bad, w);
    }), "UseBridgeStateCodec refuses non-finite Where (#13417)");
    Check.That(Throws(() =>
    {
        ArrayBufferWriter<byte> w = new();
        UseBridgeState bad = new(3L, [validPending with { Everything = true, Item = "ration" }]);
        bridgeCodec.Encode(in bad, w);
    }), "UseBridgeStateCodec refuses Everything combined with Item (#13417)");

    UseBridgeState emptyBridge = new(0L, []);
    ArrayBufferWriter<byte> emptyBridgeWriter = new();
    bridgeCodec.Encode(in emptyBridge, emptyBridgeWriter);
    UseBridgeState decodedEmptyBridge = bridgeCodec.Decode(emptyBridgeWriter.WrittenSpan);
    Check.That(decodedEmptyBridge.NextId == 0L && decodedEmptyBridge.Pending.Count == 0,
        "UseBridgeStateCodec round-trips empty UseBridgeState cleanly (#13417)");

    // Canonical StateSnapshot JSON round-trip verification across all 10 Worlds state types (#13417).
    ActorId snapAlice = new(11UL);
    ActorId snapBob = new(22UL);

    void VerifySnapshot<T>(string label, T canonical, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, string legacyJson)
    {
        string json1 = StateSnapshot.Write(canonical, typeInfo);
        T restored = StateSnapshot.RoundTrip(canonical, typeInfo);
        string json2 = StateSnapshot.Write(restored, typeInfo);
        Check.That(string.Equals(json1, json2, StringComparison.Ordinal),
            $"StateSnapshot round-trip preserves exact JSON for {label} (#13417)");
        T legacyRestored = StateSnapshot.Read(legacyJson, typeInfo);
        Check.That(legacyRestored is not null && !string.IsNullOrWhiteSpace(StateSnapshot.Write(legacyRestored, typeInfo)),
            $"StateSnapshot reads minimal legacy JSON for {label} (#13417)");
    }

    VerifySnapshot(nameof(QuestState),
        new QuestState("deliver-dispatch#1", "deliver", 120.5d)
        {
            Waits = [new QuestWaits("hand-over", 125.0d, Asks: true)],
            Limits = [new QuestRuns("by-dusk", 480.0d, 120.5d)],
            Came = [new QuestCame("picked-up", 122.0d)],
            Parts = [new QuestHolds("carrier", "player", 120.5d) { GivenBack = 310.25d, StillToDo = "none" }],
            End = "kept",
            EndedAt = 310.25d,
            Fault = "late-notice",
            Asker = "port-factor",
            AskedAt = 119.0d,
            Answer = QuestAnswer.Yes,
            AnsweredAt = 120.5d,
        },
        WorldsSnapshotJson.Default.QuestState,
        """{"Name":"deliver-dispatch#1","Kind":"deliver","Began":120.5}""");

    VerifySnapshot(nameof(JourneyState),
        new JourneyState("salt-wagon", "north-road", 420.5d, 100.0d, 2.4d, 2, [snapAlice, snapBob])
        {
            Held = new Held(Halt.Gate, "north-gate", Stays: true),
            Across = new Across("fallen-oak", 510.0d),
            Back = [new Vector3(12f, 1.5f, -8f), new Vector3(10f, 1.5f, -4f)],
            Rejoins = 435.0d,
        },
        WorldsSnapshotJson.Default.JourneyState,
        """{"Name":"salt-wagon","Road":"north-road","Metres":420.5,"Since":100,"Speed":2.4,"Passed":2,"People":[{"Value":11}]}""");

    VerifySnapshot(nameof(ThreatState),
        new ThreatState
        {
            SinceKnown = 1.25f,
            HasShot = true,
            WantsTurn = true,
            Waited = 0.85f,
            SinceAsked = 0.35f,
        },
        WorldsSnapshotJson.Default.ThreatState,
        """{"SinceKnown":1.25,"HasShot":true}""");

    VerifySnapshot(nameof(CarriedOffState),
        new CarriedOffState(["11:crate:shop", "22:keg:inn"]),
        WorldsSnapshotJson.Default.CarriedOffState,
        """{"Keys":["11:crate:shop"]}""");

    VerifySnapshot(nameof(CarryState),
        new CarryState(
            NextImpactId: 7UL,
            Objects:
            [
                new CarriedObjectState(
                    Id: "crate:snap-1",
                    Phase: CarryPhase.Held,
                    Spot: new Spot("overworld", new Vector3(1.5f, 0.8f, -2.25f), 0.75f),
                    Rotation: Quaternion.CreateFromYawPitchRoll(0.5f, 0.1f, 0f),
                    LinearVelocity: new Vector3(0.2f, 0.1f, -0.3f),
                    AngularVelocity: new Vector3(0f, 0.4f, 0f),
                    LastSafeSpot: new Spot("overworld", new Vector3(1.0f, 0f, -2.0f), 0.5f),
                    Carrier: snapAlice,
                    OccupiedHands: Hands.Both,
                    ThrownBy: snapBob,
                    SupportId: "bench-1",
                    ReachedHold: true,
                    ThrowImpactReported: true,
                    ImpactCooldown: 0.25f,
                    LiftedFrom: new Spot("overworld", new Vector3(0f, 0f, -1.5f), 0f),
                    ThrowGrace: 0.15f,
                    LastImpactTarget: "wall-1"),
            ]),
        WorldsSnapshotJson.Default.CarryState,
        """{"NextImpactId":1,"Objects":[{"Id":"crate:snap-1","Phase":0,"Spot":{"Place":"overworld","Feet":{"X":1,"Y":0,"Z":-2},"Yaw":0},"Rotation":{"X":0,"Y":0,"Z":0,"W":1},"LinearVelocity":{"X":0,"Y":0,"Z":0},"AngularVelocity":{"X":0,"Y":0,"Z":0},"LastSafeSpot":{"Place":"overworld","Feet":{"X":1,"Y":0,"Z":-2},"Yaw":0}}]}""");

    VerifySnapshot(nameof(UseBridgeState),
        new UseBridgeState(
            NextId: 5L,
            Pending:
            [
                new PendingUseState(
                    Id: 5L,
                    Who: snapAlice,
                    Thing: "stall:harbour",
                    Verb: "take",
                    Words: "Steal (Port Provisioner)",
                    Minded: true,
                    Into: 0.2f,
                    Takes: 0.5f,
                    Where: new Vector3(0f, 1f, -1f),
                    Item: "ration",
                    Many: 4UL,
                    Onto: 2,
                    Stack: "stack.1",
                    LotIndex: 0,
                    SameKindCount: 1),
            ]),
        WorldsSnapshotJson.Default.UseBridgeState,
        """{"NextId":5,"Pending":[]}""");

    VerifySnapshot(nameof(ThingsState),
        new ThingsState(
            PutDown: 3UL,
            Changed:
            [
                new ThingState("stall:harbour", Found: true, Gone: false, new Dictionary<string, string> { ["holds"] = "10 ration:8:shop No" }),
            ]),
        WorldsSnapshotJson.Default.ThingsState,
        """{"PutDown":3,"Changed":[]}""");

    VerifySnapshot(nameof(KnowledgeState),
        new KnowledgeState(
            Count: 2L,
            Holders:
            [
                new Knows("person:keeper", [new Learned(new Account("player", "stole from shop") { Number = 1L, Began = "person:keeper" }, How.Saw, Since: 42.0d) { From = "person:keeper" }]),
            ]),
        WorldsSnapshotJson.Default.KnowledgeState,
        """{"Count":2,"Holders":[]}""");

    VerifySnapshot(nameof(ClockState),
        new ClockState(Now: 3600.5d, Played: 142.25d)
        {
            Passages = [new PassageState("sleep", 3600.5d, 4200.5d, 60.0d)],
            StoppedBy = new Interruption("wolf", "A wolf howled."),
        },
        WorldsSnapshotJson.Default.ClockState,
        """{"Now":3600.5}""");

    VerifySnapshot(nameof(ConditionState),
        new ConditionState(
            Count: 2L,
            Effects: [new EffectState("chill", 1, 1.5d, 10.0d, 10.0d, 60.0d, 3, true) { By = snapAlice, From = "storm" }],
            Gauges: [new GaugeState("stamina", 0.65d, ["winded"])]),
        WorldsSnapshotJson.Default.ConditionState,
        """{"Count":2,"Effects":[]}""");

    // Live TakingWitnesses.Read() / Restore(CarriedOffState) round-trip through StateSnapshot (#13417).
    {
        RustyWorlds.Between.Barriers snapBarriers = new(null!, default!);
        using Rusty.Engine.Entities.EntityStore snapEntities = new();
        snapEntities.Register(Rusty.Engine.Entities.EngineComponentTypes.Transform);
        SnapshotWitnessRules snapRules = new();
        Ledger<object, object> snapLedger = new(snapRules);
        Roster snapRoster = new(snapEntities, snapLedger, snapRules, now: 0d);
        Knowledge snapKnowledge = new(snapRules);
        Uniforms snapUniforms = new(snapKnowledge, snapRules);
        TakingWitnesses liveWitnesses = new(snapRoster, snapBarriers, snapUniforms, _ => "player", o => o.Group, () => 10d);
        liveWitnesses.Restore(new CarriedOffState(["11:crate:harbour", "22:keg:inn"]));
        CarriedOffState roundTrippedCarriedOff = StateSnapshot.RoundTrip(liveWitnesses.Read(), WorldsSnapshotJson.Default.CarriedOffState);
        TakingWitnesses restoredWitnesses = new(snapRoster, snapBarriers, snapUniforms, _ => "player", o => o.Group, () => 10d);
        restoredWitnesses.Restore(roundTrippedCarriedOff);
        Check.That(restoredWitnesses.Read().Keys.SequenceEqual(["11:crate:harbour", "22:keg:inn"]),
            "TakingWitnesses.Read()/Restore(CarriedOffState) round-trips cleanly via StateSnapshot (#13417)");
    }

    // Living-world Days routine state round-trips via StateSnapshot & TownRoutinesCodec (#13422).
    VerifySnapshot(nameof(WeatherShelterState),
        new WeatherShelterState(SpellSince: 425.0d, Sheltering: [snapAlice, snapBob]),
        WorldsSnapshotJson.Default.WeatherShelterState,
        """{"SpellSince":null,"Sheltering":[]}""");

    VerifySnapshot(nameof(SetOutEntry),
        new SetOutEntry(
            snapAlice,
            "fetch-lantern",
            480.0d,
            new RustyWorlds.Days.Stay("fetch-lantern", Ends.On(540.0d))
            {
                Where = Whereabouts.At(new Spot("land", new Vector3(12f, 10f, -8f), 0.5f)),
            }),
        WorldsSnapshotJson.Default.SetOutEntry,
        """{"Who":{"Value":11},"What":"fetch-lantern","Since":480,"Stay":{"Does":"fetch-lantern","Until":{"At":540,"With":null}}}""");

    {
        WeatherShelter liveShelter = new(
            new SnapshotWeatherRules(),
            _ => new WeatherReading(0.8d, Since: 425.0d))
        {
            Threshold = 0.25d,
        };
        liveShelter.Advance(430.0d, [snapAlice, snapBob]);
        WeatherShelterState rtShelter = StateSnapshot.RoundTrip(liveShelter.Read(), WorldsSnapshotJson.Default.WeatherShelterState);
        WeatherShelter restoredShelter = new(
            new SnapshotWeatherRules(),
            _ => new WeatherReading(0.8d, Since: 425.0d))
        {
            Threshold = 0.25d,
        };
        restoredShelter.Restore(rtShelter);
        Check.That(restoredShelter.Read().SpellSince == 425.0d
            && restoredShelter.Read().Sheltering.SequenceEqual([snapAlice, snapBob])
            && restoredShelter.IsActivelySheltering(snapAlice)
            && restoredShelter.IsActivelySheltering(snapBob),
            "WeatherShelter.Read()/Restore(WeatherShelterState) round-trips cleanly via StateSnapshot (#13422)");
    }

    TownRoutinesCodec routinesCodec = new(identity);
    Check.That(Throws(() => routinesCodec.Encode(new TownRoutinesSnapshot(
        "town:Port Lee",
        new WeatherShelterState(425.0d, [snapBob, snapAlice]),
        null,
        []))), "TownRoutinesCodec refuses unsorted sheltering ActorIds (#13422)");
    Check.That(Throws(() => routinesCodec.Encode(new TownRoutinesSnapshot(
        "town:Port Lee",
        new WeatherShelterState(double.NaN, [snapAlice]),
        null,
        []))), "TownRoutinesCodec refuses non-finite SpellSince (#13422)");
    Check.That(Throws(() => routinesCodec.Encode(new TownRoutinesSnapshot(
        "town:Port Lee",
        new WeatherShelterState(null, []),
        null,
        [new SavedErrandEntry(snapAlice, "bad", 500d, "errand", 450d, "arrival", false, "errand-bad")]))),
        "TownRoutinesCodec refuses errand with UntilSeconds <= SinceSeconds (#13422)");
    byte[] emptyRoutinesBytes = routinesCodec.Encode(TownRoutinesSnapshot.Empty);
    TownRoutinesSnapshot decodedEmptyRoutines = routinesCodec.Decode(emptyRoutinesBytes);
    Check.That(decodedEmptyRoutines.IsEmpty, "TownRoutinesCodec round-trips empty TownRoutinesSnapshot cleanly (#13422)");

    // WeatherShelterClockState onset-stack persistence & fail-closed validation (#13422 R13422-2).
    TownRoutinesSnapshot onsetSnapshot = new(
        "town:Port Lee",
        new WeatherShelterState(null, []),
        null,
        [],
        new WeatherShelterClockState(
            WasBadWeather: true,
            SpellSinceSeconds: 1850.0d,
            LastObservedMinute: 6362L,
            Precipitation: [new ChannelOnsetPoint(0.0d, WeatherShelterClockState.SettledSentinel), new ChannelOnsetPoint(0.80d, 6361L)],
            Cold: [new ChannelOnsetPoint(0.0d, WeatherShelterClockState.SettledSentinel), new ChannelOnsetPoint(0.40d, 6361L)],
            Wind: [new ChannelOnsetPoint(0.0d, WeatherShelterClockState.SettledSentinel), new ChannelOnsetPoint(0.55d, 6361L)]));
    Check.That(!onsetSnapshot.IsEmpty, "TownRoutinesSnapshot with active WeatherClock onset is non-empty (#13422 R13422-2)");
    TownRoutinesSnapshot decodedOnset = routinesCodec.Decode(routinesCodec.Encode(onsetSnapshot));
    Check.That(TownRoutinesSnapshot.ContentEquals(onsetSnapshot, decodedOnset),
        "TownRoutinesCodec round-trips WeatherShelterClockState onset stacks accurately (#13422 R13422-2)");
    Check.That(Throws(() => routinesCodec.Encode(onsetSnapshot with
        {
            WeatherClock = onsetSnapshot.WeatherClock! with { LastObservedMinute = WeatherShelterClockState.SettledSentinel },
        })), "TownRoutinesCodec refuses unset WeatherClock LastObservedMinute (#13422 R13422-2)");
    Check.That(Throws(() => routinesCodec.Encode(onsetSnapshot with
        {
            WeatherClock = onsetSnapshot.WeatherClock! with
            {
                Precipitation = [new ChannelOnsetPoint(0.50d, 6360L), new ChannelOnsetPoint(0.50d, 6361L)],
            },
        })), "TownRoutinesCodec refuses non-ascending WeatherClock onset values (#13422 R13422-2)");
    Check.That(Throws(() => routinesCodec.Encode(onsetSnapshot with
        {
            WeatherClock = onsetSnapshot.WeatherClock! with
            {
                Precipitation = [new ChannelOnsetPoint(0.20d, 6361L), new ChannelOnsetPoint(0.80d, 6360L)],
            },
        })), "TownRoutinesCodec refuses decreasing WeatherClock onset timestamps (#13422 R13422-2)");
    Check.That(Throws(() => routinesCodec.Encode(onsetSnapshot with
        {
            WeatherClock = onsetSnapshot.WeatherClock! with
            {
                Precipitation = [new ChannelOnsetPoint(0.80d, 6363L)],
            },
        })), "TownRoutinesCodec refuses future WeatherClock SinceMinute > LastObservedMinute (#13422 R13422-2)");
    Check.That(Throws(() => routinesCodec.Encode(onsetSnapshot with
        {
            WeatherClock = onsetSnapshot.WeatherClock! with
            {
                Cold = [new ChannelOnsetPoint(-0.1d, 6361L)],
            },
        })), "TownRoutinesCodec refuses negative WeatherClock channel value (#13422 R13422-2)");
}

return Check.Finish("SaveCore");

static bool Throws(Action action)
{
    try
    {
        action();
        return false;
    }
    catch (Exception failure) when (failure is InvalidOperationException or ArgumentException or OverflowException)
    {
        return true;
    }
}

static bool Refuses<T>(IProductStateCodec<T> codec, byte[] bytes) => Throws(() => codec.Decode(bytes));

/// <summary>
/// One saved key's codec with a sample state, and the tamper matrix every stored form must refuse:
/// the header's identity, the counted length, and the fingerprint over the records.
/// </summary>
internal sealed record SavedForm(SaveKey Key, string Name, Action<Action<bool, string>> Run)
{
    internal static SavedForm For<T>(SaveKey key, IProductStateCodec<T> codec, T sample, int recordBytes,
        Func<T, T, bool> same, Func<ulong, IProductStateCodec<T>>? forSeed) => new(key, key.Key, check =>
    {
        byte[] honest = Encode(codec, sample);
        T back = codec.Decode(honest);
        check(same(sample, back), $"{key.Key} must round-trip");
        check(Encode(codec, back).SequenceEqual(honest), $"{key.Key} must encode the same facts to the same bytes");
        check(BinaryPrimitives.ReadUInt32LittleEndian(honest) == key.Magic, $"{key.Key} must start with its manifest magic");
        check(BinaryPrimitives.ReadInt32LittleEndian(honest.AsSpan(4)) == key.Schema, $"{key.Key} must carry its manifest schema");
        int count = BinaryPrimitives.ReadInt32LittleEndian(honest.AsSpan(20));
        check(honest.Length == SaveEnvelope.HeaderBytes + (count * recordBytes), $"{key.Key} must be its header plus its counted records");

        (string Case, byte[] Bytes)[] tampered =
        [
            ("an empty blob", []),
            ("a header cut short", honest[..(SaveEnvelope.HeaderBytes - 1)]),
            ("the wrong magic", Flip(honest, 0)),
            ("another schema", Flip(honest, 4)),
            ("another generator version", Flip(honest, 8)),
            ("another seed", Flip(honest, 12)),
            ("a negative count", With(honest, 20, -1)),
            ("a count past the records", With(honest, 20, count + 1)),
            ("a huge count", With(honest, 20, int.MaxValue)),
            ("a fingerprint changed", Flip(honest, 24)),
            ("a record byte changed", Flip(honest, honest.Length - 1)),
            ("the last byte cut", honest[..^1]),
            ("a byte appended", [.. honest, 0]),
            ("the blob twice over", [.. honest, .. honest]),
        ];
        foreach ((string name, byte[] bytes) in tampered)
        {
            check(Refuses(codec, bytes), $"{key.Key} must refuse {name}");
        }

        if (forSeed is not null) check(Refuses(forSeed(0x0BAD_5EEDUL), honest), $"{key.Key} must refuse a save from another world");
    });

    private static byte[] Encode<T>(IProductStateCodec<T> codec, T state)
    {
        ArrayBufferWriter<byte> writer = new();
        codec.Encode(in state, writer);
        return writer.WrittenSpan.ToArray();
    }

    private static byte[] Flip(byte[] bytes, int offset)
    {
        byte[] copy = [.. bytes];
        copy[offset] ^= 0x5A;
        return copy;
    }

    private static byte[] With(byte[] bytes, int offset, int value)
    {
        byte[] copy = [.. bytes];
        BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(offset), value);
        return copy;
    }

    private static bool Refuses<T>(IProductStateCodec<T> codec, byte[] bytes)
    {
        try
        {
            codec.Decode(bytes);
            return false;
        }
        catch (Exception failure) when (failure is InvalidOperationException or ArgumentException or OverflowException)
        {
            return true;
        }
    }
}
