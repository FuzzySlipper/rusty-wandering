namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// One persisted key: where it lives in the product's scope, where a discarded copy is kept,
/// which owner writes it, and the magic and schema its stored form begins with.
/// </summary>
internal sealed record SaveKey(string Key, string BackupKey, string Owner, uint Magic, int Schema);

/// <summary>
/// Every key the product saves, in one place. Each owner reads its key from here, so a new saved
/// state family is added here first, and nothing is persisted that this list does not name.
///
/// Every stored form shares <see cref="SaveEnvelope"/>'s header: the world identity (generator
/// version and seed) it belongs to, a record count and a fingerprint. Under the settled policy -
/// worlds are disposable - a save that does not decode for this world is discarded, the world
/// regenerates, and the discarded bytes are kept as the key's one backup.
///
/// The generated-chunk cache is not a save: it lives in its own scope, is keyed by the
/// generator's fingerprint, and can be deleted at any time without losing anything.
/// </summary>
internal static class SaveManifest
{
    internal static SaveKey WorldMap { get; } =
        new("world/map", "world/map.backup", "WorldCatalog", 0x50414D57, 1);
    /// <summary>The player's voxel edits: the overlay over the generated world.</summary>
    internal static SaveKey TerrainOverlay { get; } =
        new("terrain/overlay", "terrain/overlay.backup", "TerrainOverlayStore", 0x4F54_5343, 1);

    /// <summary>The places the player has seen or reached.</summary>
    internal static SaveKey DiscoveryJournal { get; } =
        new("discovery/journal", "discovery/journal.backup", "DiscoveryModule", 0x4A4F_5552, 1);

    /// <summary>The doors, containers and lights standing in edited cells.</summary>
    internal static SaveKey BlockEntities { get; } =
        new("build/entities", "build/entities.backup", "BlockEntityStore", 0x544E_4542, 1);

    /// <summary>The construction pieces the player has built (#9729).</summary>
    internal static SaveKey BuildPieces { get; } =
        new("build/pieces", "build/pieces.backup", "BuildPieceStore", 0x5345_4350, 1);

    /// <summary>Built pieces a charge has bitten into: each piece and its craters (#9731).</summary>
    internal static SaveKey BuildRemnants { get; } =
        new("build/remnants", "build/remnants.backup", "BuildPieceModule", 0x4D4E_4552, 1);

    /// <summary>Where the player stands, which way they look, stance, recovery state, water state, and what they have earned (#13193, #13244).</summary>
    internal static SaveKey PlayerContinuation { get; } =
        new("player/continuation", "player/continuation.backup", "PlayerContinuationStore", 0x5952_4C50, 3);

    /// <summary>The time of day and the difficulty: the world's conditions.</summary>
    internal static SaveKey WorldConditions { get; } =
        new("world/conditions", "world/conditions.backup", "WorldConditionsModule", 0x444E_4F43, 1);

    /// <summary>What the expedition owns and its survival tracks, in one record: the pack, the gear worn, the goods on the sled, and hunger, breath, wetness and chill (#11804, #12503, #12510).</summary>
    internal static SaveKey PlayerInventory { get; } =
        new("player/inventory", "player/inventory.backup", "Holdings", 0x5652_4E49, 5);

    /// <summary>The player's saved hotbar bindings and chosen place (<see cref="RustyWorlds.Hotbars.HotbarState"/>, #12729).</summary>
    internal static SaveKey PlayerHotbar { get; } =
        new("player/hotbar", "player/hotbar.backup", "PlayerActionModule", 0x5242_5448, 1);

    /// <summary>Remaining seconds of owed pack-use hold-up time (<see cref="RustyWorlds.Handling.Uses.Owed"/>, #12730).</summary>
    internal static SaveKey PlayerPackUseHold { get; } =
        new("player/pack-use-hold", "player/pack-use-hold.backup", "PlayerActionModule", 0x4855_5057, 1);

    /// <summary>Where the expedition calls home on the map.</summary>
    internal static SaveKey TravelHome { get; } =
        new("travel/home", "travel/home.backup", "HomeMarkerStore", 0x454D_4F48, 1);

    /// <summary>Where the expedition's sled stands.</summary>
    internal static SaveKey TravelSled { get; } =
        new("travel/sled", "travel/sled.backup", "SledStore", 0x4445_4C53, 2);

    /// <summary>The expedition's boat (#9879): its kind, where it lies and its heading.</summary>
    internal static SaveKey TravelBoat { get; } =
        new("travel/boat", "travel/boat.backup", "BoatStore", 0x5441_4F42, 1);

    /// <summary>The encounter the journey has come to and not got past (#12752).</summary>
    internal static SaveKey TravelEncounter { get; } =
        new("travel/encounter", "travel/encounter.backup", "TravelEncounterStore", 0x544E_4345, 2);

    /// <summary>The river stage's stores (#9878 review): carried between sessions, as no warm-up recovers them.</summary>
    internal static SaveKey WaterStage { get; } =
        new("water/stage", "water/stage.backup", "RiverStageStore", 0x4754_5357, 1);

    /// <summary>The snow lying around where the party has been (#10068): its depth per cell.</summary>
    internal static SaveKey WeatherSnow { get; } =
        new("weather/snow", "weather/snow.backup", "SnowModule", 0x574F_4E53, 1);

    /// <summary>Grass fire scars (#10296): when each column of burnt ground burnt, so it grows back on time.</summary>
    internal static SaveKey ChemistryScars { get; } =
        new("chemistry/scars", "chemistry/scars.backup", "BurnScars", 0x5352_4353, 1);

    /// <summary>Everyone something has happened to (#12607, #13246, #13266): who is hurt, per-actor Dice/Chooser/Courage state, and which animals each herd has lost and got back (#10567).</summary>
    internal static SaveKey ActorLedger { get; } =
        new("actors/ledger", "actors/ledger.backup", "GameActors", 0x5254_4341, 5);

    /// <summary>How the expedition's towns have changed (#11407): each block swapped in, where and since when.</summary>
    internal static SaveKey TownDevelopment { get; } =
        new("towns/development", "towns/development.backup", "TownDevelopmentStore", 0x5645_4454, 1);

    /// <summary>Lingering open-air black-powder smoke clouds (#12436): saved in world coordinates so a reload restores active banks.</summary>
    internal static SaveKey PowderSmoke { get; } =
        new("combat/powder-smoke", "combat/powder-smoke.backup", "PowderSmokeModule", 0x4B4D_5350, 1);

    /// <summary>Per-firearm loaded chambers/barrels, reserves, bayonets/stocks, and resumable reload work (#12145).</summary>
    internal static SaveKey FirearmArmory { get; } =
        new("combat/firearm-armory", "combat/firearm-armory.backup", "CombatModule", 0x4D52_4146, 1);

    /// <summary>Interactive world things (#13108, #13273): door open/shut states, partially looted caches, chests, ground drop bags, owned town goods, and carry-off witness deduplication keys.</summary>
    internal static SaveKey WorldThings { get; } =
        new("world/things", "world/things.backup", "WorldThingsModule", 0x474E_4854, 2);

    /// <summary>Physical carrying state for loose frontier objects (<see cref="RustyWorlds.Handling.CarryState"/>, #13267): settled, held, airborne, and settling poses, velocity, hands, and impact deduplication.</summary>
    internal static SaveKey WorldCarrying { get; } =
        new("world/carrying", "world/carrying.backup", "WorldThingsModule", 0x5952_4357, 1);

    /// <summary>Pending timed screen-to-world container uses (<see cref="RustyWorlds.Handling.UseBridgeState"/>, #13417) so active takes/puts survive save and reload cleanly.</summary>
    internal static SaveKey WorldUseBridge { get; } =
        new("world/use-bridge", "world/use-bridge.backup", "WorldThingsModule", 0x4253_5557, 1);

    /// <summary>Frontier town trade (#13113): player coin purse, pack ownership marks, opened shop tills/stock, and daily restock flows.</summary>
    internal static SaveKey TownTrade { get; } =
        new("towns/trade", "towns/trade.backup", "WanderingTradeModule", 0x4452_5457, 1);

    /// <summary>Shared perception &amp; witness state (#13112): Knowledge, pruned Traces, and active Noticers.</summary>
    internal static SaveKey WorldNoticing { get; } =
        new("world/noticing", "world/noticing.backup", "WanderingNoticingModule", 0x4354_4E57, 1);

    /// <summary>Active combat &amp; blast state (#13157, #13182, #13194, #13243): shared Strikes, burning Blasts fuses, placed kegs, Doing (including push-whole/fallen), Guard, Pressure, and two-hand HeldHands.</summary>
    internal static SaveKey CombatFighting { get; } =
        new("combat/fighting", "combat/fighting.backup", "CombatModule", 0x4847_4946, 3);

    /// <summary>Active RustyWorlds.Roads travel state (#13196, #13245): RoadTravel trip record, RoadRanges pair intervals &amp; watches, RoadSightings watch states &amp; trace watches, open RoadMeetings offer, open-ground FieldRoadState legs, and active route roads/knowledge.</summary>
    internal static SaveKey TravelRoads { get; } =
        new("travel/roads", "travel/roads.backup", "RoadTravelStore", 0x4441_4F52, 3);

    /// <summary>Player airway submersion, active drowning entries, and oxygen/drowning condition state (<see cref="RustyWorlds.Moving.AirwayState"/>, #13244).</summary>
    internal static SaveKey PlayerAirway { get; } =
        new("player/airway", "player/airway.backup", "SurvivalModule", 0x5957_5241, 1);

    /// <summary>Named-item provenance histories (<see cref="RustyWorlds.Containers.Histories"/>) and followed stack/unique item bindings across pack, worn gear, sled, world containers, and shops (#13247).</summary>
    internal static SaveKey ItemHistories { get; } =
        new("world/item-histories", "world/item-histories.backup", "Holdings", 0x5453_4948, 1);

    /// <summary>Event-driven frontier asks (<see cref="RustyWorlds.Questing.Quests"/>), quest clock anchor, and player field notes (#13247).</summary>
    internal static SaveKey Quests { get; } =
        new("world/quests", "world/quests.backup", "QuestsModule", 0x5453_5157, 1);

    /// <summary>Authoritative apart-place return stack (<see cref="RustyWorlds.Places.LocationState"/>, #13416).</summary>
    internal static SaveKey PlayerLocations { get; } =
        new("player/locations", "player/locations.backup", "WorldLocations", 0x434F_4C50, 1);

    /// <summary>Living-world town routines (<see cref="RustyWorlds.Days.WeatherShelterState"/>, post-rain linger, and active <see cref="RustyWorlds.Days.SetOut"/> errands, #13422).</summary>
    internal static SaveKey TownRoutines { get; } =
        new("towns/routines", "towns/routines.backup", "TownPeopleSim", 0x5452_4E54, 1);

    internal static IReadOnlyList<SaveKey> All { get; } =
        [WorldMap, TerrainOverlay, DiscoveryJournal, BlockEntities, BuildPieces, BuildRemnants, PlayerContinuation, WorldConditions, PlayerInventory, PlayerHotbar, PlayerPackUseHold, TravelHome, TravelSled, TravelBoat, TravelEncounter, WaterStage, WeatherSnow,
            ChemistryScars, ActorLedger, TownDevelopment, PowderSmoke, FirearmArmory, WorldThings, WorldCarrying, WorldUseBridge, TownTrade, WorldNoticing, CombatFighting, TravelRoads, PlayerAirway, ItemHistories, Quests, PlayerLocations, TownRoutines];
}
