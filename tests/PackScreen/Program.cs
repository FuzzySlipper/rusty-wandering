using System.Numerics;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Testing;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Playing;
using RustyWorlds.Presentation;
using RustyWorlds.Time;
using EngineUiValueBuilder = Rusty.Engine.UiValueBuilder;
using ProductAction = CraftSurvive.Game.Modules.Actions.PlayerAction;
using TerrainVoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

// Focused managed verification for Bucket B2 (#13110): Rusty Worlds shared Pack & Hotbar screens
// (WanderingPackScreen, Search, Gear, Wearing, PackLayout, PackFilter, PackPage, Arranging, HotbarPage).

int checks = 0;
int failures = 0;

void Check(bool condition, string label)
{
    checks++;
    if (!condition)
    {
        failures++;
        Console.Error.WriteLine($"FAIL: {label}");
    }
}

static ProductInputEvent PackInput(object data) => new()
{
    Kind = InputEventKind.DirectProductPayload,
    ValueKind = InputValueKind.ProductPayload,
    Intent = Encoding.UTF8.GetBytes("worlds.pack"),
    PayloadContract = Encoding.UTF8.GetBytes("worlds.pack.v1"),
    PayloadData = JsonSerializer.SerializeToUtf8Bytes(data),
};

static ProductInputEvent HotbarInput(object data) => new()
{
    Kind = InputEventKind.DirectProductPayload,
    ValueKind = InputValueKind.ProductPayload,
    Intent = Encoding.UTF8.GetBytes("worlds.hotbar"),
    PayloadContract = Encoding.UTF8.GetBytes("worlds.hotbar.v1"),
    PayloadData = JsonSerializer.SerializeToUtf8Bytes(data),
};

string tempRoot = Path.Combine(Path.GetTempPath(), $"rw-packscreen-{Guid.NewGuid():N}");
Directory.CreateDirectory(tempRoot);
static string FindContentRoot()
{
    string? dir = AppContext.BaseDirectory;
    while (!string.IsNullOrEmpty(dir))
    {
        string candidate = Path.Combine(dir, "content", "game");
        if (Directory.Exists(candidate)) return candidate;
        dir = Directory.GetParent(dir)?.FullName;
    }
    throw new DirectoryNotFoundException("Could not locate content/game");
}
string contentRoot = FindContentRoot();
string[] unread = ["audio/", "people/parahuman/"];
Dictionary<string, ReadOnlyMemory<byte>> contentFiles = Directory.EnumerateFiles(contentRoot, "*", SearchOption.AllDirectories)
    .Select(path => (Path: path, Name: Path.GetRelativePath(contentRoot, path).Replace('\\', '/')))
    .Where(file => !unread.Any(skipped => file.Name.StartsWith(skipped, StringComparison.Ordinal)))
    .ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file.Path));
ProductContent productContent = new(contentFiles.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray());

try
{
using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = tempRoot, Content = contentFiles });
host.Call(engine =>
{
    WorldFrame frame = new();
    ProductStore store = new(engine);
    ProductUiPublisher ui = new(engine);
    Cues cues = new();
    TerrainConfiguration config = new(TerrainConstants.DefaultSeed, 256);
    TerrainWorld terrain = new(engine, productContent, config, frame, store, ui);
    terrain.Start();
    PlayerInputState inputState = new(engine);
    PlayerController player = new(engine, terrain, frame, store, ui, cues, Vector2.Zero, inputState);
    DayNightSky sky = new(engine, () => Vector3.Zero, () => terrain.ActiveSession);
    WorldConditionsModule conditions = new(engine, store, terrain.SaveIdentity, sky, () => false, ui);
    Holdings holdings = new(engine, store, terrain.SaveIdentity);
    SurvivalModule survival = new(holdings, player, conditions, ui, () => 999d, () => default, () => "Clear");
    DiscoveryModule discovery = new(engine, terrain, player, store, ui);
    InventoryModule inventory = new(holdings, terrain.SaveIdentity.Seed, player, discovery, survival, ui, cues);
    DungeonModule dungeons = new(engine, terrain, player, conditions, sky, ui);
    BlockEntityIndex entities = new();
    BlastModule blast = new(terrain, frame, entities, cues);
    BuildModule build = new(terrain, entities, player.Occupies);
    WorldBarriers barriers = new(engine.Spatial, () => player.Session, () => terrain.Session);

    bool sledNear = true;
    Vector3 playerFeet = new(0f, 10f, 0f);
    WorldThingsModule worldThings = new(
        engine,
        store,
        terrain.SaveIdentity,
        holdings,
        barriers,
        frame,
        (_, _) => 10d,
        () => false,
        onInventoryMutated: inventory.RefreshAfterExternalTransfer);

    inventory.OnDropToWorld = (item, count) =>
    {
        worldThings.DropToGround(playerFeet, 0f, -Vector3.UnitZ, item, count);
        return true;
    };

    PlayerActionModule actions = new(player, blast, build, inventory, survival, conditions, dungeons, ui, cues, frame,
        combat: null, engine: engine, store: store, saveIdentity: terrain.SaveIdentity);

    double tradeHours = 8.0d;
    WanderingTradeModule trade = new(engine, store, terrain.SaveIdentity, holdings, () => tradeHours);
    trade.OnTradeMutated = inventory.RefreshAfterExternalTransfer;

    WanderingPackScreen screen = new(
        engine.Spatial,
        () => player.Session,
        holdings,
        inventory,
        actions,
        worldThings,
        isSledNear: () => sledNear,
        playerWorldFeet: () => playerFeet,
        trade: trade);

    terrain.Start();
    player.Start();
    conditions.Start();
    survival.Start();
    discovery.Start();
    inventory.Start();
    trade.Start();
    worldThings.Start();

    string WritePackJson()
    {
        EngineUiValueBuilder builder = new();
        screen.WritePack(builder);
        return Encoding.UTF8.GetString(builder.Utf8);
    }

    string WriteHotbarJson()
    {
        EngineUiValueBuilder builder = new();
        screen.WriteHotbar(builder);
        return Encoding.UTF8.GetString(builder.Utf8);
    }

    try
    {
        // =========================================================================
        // 1. Open Pack, Projection, & KeptPart revision caching
        // =========================================================================
        inventory.Grant("torch", 6);
        inventory.Grant("ration", 4);
        inventory.Grant("bandage", 3);
        inventory.Grant("coat", 1);
        inventory.Grant("hatchet", 1);
        inventory.Grant("bowie", 1);

        Check(screen.OpenPack() is null, "1.1 OpenPack succeeds");
        Check(screen.IsOpen, "1.2 screen reports IsOpen");

        string firstJson = WritePackJson();
        Check(firstJson.Contains("Your pack", StringComparison.Ordinal), "1.3 PackPage writes own side title");
        Check(firstJson.Contains("Sort pack", StringComparison.Ordinal), "1.4 PackPage writes Sort pack button");
        Check(firstJson.Contains("Oilskin Greatcoat", StringComparison.Ordinal), "1.5 PackPage writes wearable coat");
        Check(firstJson.Contains("Frontier Blade", StringComparison.Ordinal), "1.6 PackPage writes worn Frontier Blade in Gear");
        Check(firstJson.Contains("Weapon Frontier Blade", StringComparison.Ordinal), "1.7 PackPage writes Wears stats summary");
        Check(firstJson.Contains("Supplies", StringComparison.Ordinal) && firstJson.Contains("Light & Gear", StringComparison.Ordinal),
            "1.8 PackPage writes category filters");

        // Acknowledge revision 1 -> subsequent cursor step does NOT resend full sides!
        screen.HandleInput([PackInput(new { act = "have", revision = 1 })]);
        screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Size1: 1, Size2: 0, Name: "go"));
        string stepJson = WritePackJson();
        Check(!stepJson.Contains("Your pack", StringComparison.Ordinal), "1.9 KeptPart omits sides on cursor step after revision ack");

        // =========================================================================
        // 2. Same-side drag/move, split-half, and Sort pack leaving hotbar 0..8 alone
        // =========================================================================
        // Move Torch from its slot onto slot 0 (hotbar 1) and Ration onto slot 15 (pack).
        int torchSlot = inventory.Held().First(s => s.Item == ItemCatalog.Torch).Slot;
        string torchKey = screen.Search.Mine.Places[torchSlot]!.Value.Lot.Key;
        if (torchSlot != 0)
        {
            screen.HandleInput([
                PackInput(new { act = "pick", own = true, place = torchSlot, key = torchKey }),
                PackInput(new { act = "put", own = true, place = 0, key = screen.Search.Mine.Places[0]?.Lot.Key, carries = torchKey, dragged = true }),
            ]);
        }
        Check(inventory.Held().Any(s => s.Slot == 0 && s.Item == ItemCatalog.Torch && s.Count == 6), "2.1 Drag moves Torch onto hotbar slot 0");

        // Split half of Torch (6 -> 3) from slot 0 into empty pack slot 20
        string torchKey0 = screen.Search.Mine.Places[0]!.Value.Lot.Key;
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = 0, key = torchKey0, half = true }),
            PackInput(new { act = "put", own = true, place = 20, key = (string?)null, carries = torchKey0, dragged = true }),
        ]);
        Check(inventory.Held().Any(s => s.Slot == 0 && s.Item == ItemCatalog.Torch && s.Count == 3), "2.2 Split-half leaves 3 Torch in slot 0");
        Check(inventory.Held().Any(s => s.Slot == 20 && s.Item == ItemCatalog.Torch && s.Count == 3), "2.3 Split-half places 3 Torch in slot 20");

        // Sort pack: must leave hotbar slot 0 (Torch x3) untouched and pack slots 9..35 sorted & compacted from slot 9!
        screen.HandleInput([PackInput(new { act = "sort", own = true })]);
        Check(inventory.Held().Any(s => s.Slot == 0 && s.Item == ItemCatalog.Torch && s.Count == 3), "2.4 Sort pack leaves hotbar slot 0 untouched");
        Check(inventory.Held().Where(s => s.Slot >= InventorySlots.HotbarSlots).All(s => s.Slot < 20), "2.5 Sort pack compacts pack slots starting at slot 9");

        // =========================================================================
        // 3. 2x3 Worn Gear places + #11804 carry-capacity swap validation
        // =========================================================================
        int coatSlot = inventory.Held().First(s => s.Item == ItemCatalog.Coat).Slot;
        string coatKey = screen.Search.Mine.Places[coatSlot]!.Value.Lot.Key;

        // Invalid socket (Head) refuses Coat without equipping
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = coatSlot, key = coatKey }),
            PackInput(new { act = "put", own = true, place = -1, worn = "head", key = (string?)null, carries = coatKey, dragged = true }),
        ]);
        Check(!holdings.Worn.ContainsKey(EquipmentSlot.Head) && !holdings.Worn.ContainsKey(EquipmentSlot.Body),
            "3.1 Dragging Oilskin Greatcoat onto Head socket is refused");
        Check(screen.Search.Carried is null, "3.2 Refused drag ends with nothing left in hand");

        // Valid socket (Body) equips Oilskin Greatcoat and updates Armour / Warmth / Waterproof summary
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = coatSlot, key = coatKey }),
            PackInput(new { act = "put", own = true, place = -1, worn = "body", key = (string?)null, carries = coatKey, dragged = true }),
        ]);
        Check(holdings.Worn.TryGetValue(EquipmentSlot.Body, out CatalogItem? wornBody) && wornBody == ItemCatalog.Coat,
            "3.3 Dragging Oilskin Greatcoat onto Body socket equips it in Holdings.Worn");
        Check(screen.Wears(screen.Search).Any(line => line.Contains("Armour 6", StringComparison.Ordinal)),
            "3.4 Wears summary reflects equipped Armour 6");

        // Drag Oilskin Greatcoat off Body directly to specific pack slot 25
        string wornCoatKey = screen.Search.Mine.Worn.First(w => w.Place.Id.Value == "body").Line!.Value.Lot.Key;
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = -1, worn = "body", key = wornCoatKey }),
            PackInput(new { act = "put", own = true, place = 25, key = (string?)null, carries = wornCoatKey, dragged = true }),
        ]);
        Check(!holdings.Worn.ContainsKey(EquipmentSlot.Body), "3.5 Dragging Coat off Body unequips it");
        Check(inventory.Held().Any(s => s.Slot == 25 && s.Item == ItemCatalog.Coat), "3.6 Unequipped Coat lands in exact requested pack slot 25");

        // #11804 carry-capacity edge: fill PackLoad to exact CarryLimit (120)
        int neededLoad = (int)(ItemCatalog.CarryLimit - holdings.PackLoad);
        inventory.Grant("cloth", neededLoad);
        Check(holdings.PackLoad == ItemCatalog.CarryLimit, $"3.7 Pack filled to exact CarryLimit ({holdings.PackLoad}/{ItemCatalog.CarryLimit})");
        screen.Update();

        // At 120/120, taking off Frontier Blade (weight 2) to empty slot 28 must be REFUSED
        string bladeKey = screen.Search.Mine.Worn.First(w => w.Place.Id.Value == "main-hand").Line!.Value.Lot.Key;
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = -1, worn = "main-hand", key = bladeKey }),
            PackInput(new { act = "put", own = true, place = 28, key = (string?)null, carries = bladeKey, dragged = true }),
        ]);
        Check(holdings.Worn[EquipmentSlot.MainHand] == ItemCatalog.Blade, "3.8 Unequipping Blade at 120/120 carry limit is refused");
        Check(screen.LastSaid.Contains("heavy", StringComparison.OrdinalIgnoreCase), $"3.9 Refusal explains pack is too heavy (got: '{screen.LastSaid}')");

        // At 120/120, swapping Blade (weight 2) with Bowie Knife (weight 1) adds +1 net weight -> REFUSED
        int bowieSlot = inventory.Held().First(s => s.Item == ItemCatalog.Bowie).Slot;
        string bowieKey = screen.Search.Mine.Places[bowieSlot]!.Value.Lot.Key;
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = bowieSlot, key = bowieKey }),
            PackInput(new { act = "put", own = true, place = -1, worn = "main-hand", key = bladeKey, carries = bowieKey, dragged = true }),
        ]);
        Check(holdings.Worn[EquipmentSlot.MainHand] == ItemCatalog.Blade, "3.10 Swapping weight-2 Blade for weight-1 Bowie at 120/120 is refused");

        // At 120/120, swapping Blade (weight 2) with Hatchet (weight 2) has net weight delta 0 -> ALLOWED!
        int hatchetSlot = inventory.Held().First(s => s.Item == ItemCatalog.Hatchet).Slot;
        string hatchetKey = screen.Search.Mine.Places[hatchetSlot]!.Value.Lot.Key;
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = hatchetSlot, key = hatchetKey }),
            PackInput(new { act = "put", own = true, place = -1, worn = "main-hand", key = bladeKey, carries = hatchetKey, dragged = true }),
        ]);
        Check(holdings.Worn[EquipmentSlot.MainHand] == ItemCatalog.Hatchet, "3.11 Weight-neutral swap (Blade <-> Hatchet) succeeds at 120/120");
        Check(inventory.Held().Any(s => s.Slot == hatchetSlot && s.Item == ItemCatalog.Blade), "3.12 Previous Blade stows into Hatchet's former slot");

        // Drop filler cloth so pack has headroom again
        int clothSlot = inventory.Held().First(s => s.Item == ItemCatalog.Cloth).Slot;
        inventory.Drop(clothSlot, neededLoad, ItemCatalog.Cloth.Id);
        screen.Update();

        // =========================================================================
        // 4. Category PackFilter cycling (fades non-matching without moving)
        // =========================================================================
        Check(screen.Search.Filter == -1, "4.1 Filter starts at All (-1)");
        screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "filter", Count: 1));
        Check(screen.Search.Filter == 0, "4.2 Filter cycles to Supplies (0)");
        int rationSlot = inventory.Held().First(s => s.Item == ItemCatalog.Ration).Slot;
        Check(!screen.Search.Fades(screen.Search.Mine.Places[rationSlot]!.Value.Lot), "4.3 Ration is NOT faded under Supplies");
        Check(screen.Search.Fades(screen.Search.Mine.Places[0]!.Value.Lot), "4.4 Torch IS faded under Supplies");
        screen.HandleInput([PackInput(new { act = "filter", filter = -1 })]);
        Check(screen.Search.Filter == -1, "4.5 Clicking Everything resets filter to -1");

        // =========================================================================
        // 5. Two-sided Sled Cargo + World Cache / Placed Chest / Ground Bag transfers
        // =========================================================================
        holdings.Stow(ItemCatalog.Ration, 2);
        Check(screen.OpenSled() is null, "5.1 OpenSled opens two-sided Sled view");
        Check(screen.OpenContainerId == WanderingPackScreen.SledThingId, "5.2 OpenContainerId reports sled");
        Check(screen.Search.Open.Places.Count > 0, "5.3 Sled side lists stowed Ration");

        // Drag 2 Ration from Sled directly into pack slot 29
        string sledRationKey = screen.Search.Open.Places[0]!.Value.Lot.Key;
        screen.HandleInput([
            PackInput(new { act = "pick", own = false, place = 0, key = sledRationKey }),
            PackInput(new { act = "put", own = true, place = 29, key = (string?)null, carries = sledRationKey, dragged = true }),
        ]);
        Check(inventory.Held().Any(s => s.Slot == 29 && s.Item == ItemCatalog.Ration && s.Count == 2),
            "5.4 Dragging from Sled onto pack slot 29 lands Ration in slot 29");
        Check(holdings.OnSled(ItemCatalog.Ration) == 0, "5.5 Sled Ration count decremented to 0");

        // Drag 1 Torch from Pack slot 0 onto Sled
        string packTorchKey = screen.Search.Mine.Places[0]!.Value.Lot.Key;
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = 0, key = packTorchKey }),
            PackInput(new { act = "put", own = false, place = -1, key = (string?)null, carries = packTorchKey, dragged = true }),
        ]);
        Check(holdings.OnSled(ItemCatalog.Torch) == 3, "5.6 Dragging Torch from Pack to Sled stows all 3");

        // Moving away from Sled closes the open side while keeping Pack open
        sledNear = false;
        screen.Update();
        Check(screen.IsOpen && screen.OpenContainerId is null, "5.7 Walking away from Sled closes Sled side while keeping Pack open");
        sledNear = true;

        // Drop a Ground Bag via Pack Drop verb, then open that Ground Bag in two-sided Pack and take everything -> bag disappears!
        int bagsBefore = worldThings.GroundBagCount;
        int bandageSlot = inventory.Held().First(s => s.Item == ItemCatalog.Bandage).Slot;
        string bandageKey = screen.Search.Mine.Places[bandageSlot]!.Value.Lot.Key;
        screen.HandleInput([PackInput(new { act = "choose", own = true, place = bandageSlot, key = bandageKey })]);
        int dropIdx = Enumerable.Range(0, screen.Search.Offered.Count).FirstOrDefault(i => screen.Search.Offered[i].Verb == WanderingPackScreen.DropVerb, -1);
        if (dropIdx < 0)
            throw new InvalidOperationException($"DropVerb not offered! OnOwn={screen.Search.OnOwn} Chosen={screen.Search.Chosen} BandageSlot={bandageSlot} LastSaid='{screen.LastSaid}' Offered=[{string.Join(", ", screen.Search.Offered.Select(u => $"{u.Verb.Name}:{u.Words}:{u.WhyNot}"))}]");
        string dropWords = screen.Search.Says(dropIdx);
        screen.HandleInput([PackInput(new { act = "use", own = true, place = bandageSlot, key = bandageKey, verb = "drop", words = dropWords, press = 101L })]);
        Check(worldThings.GroundBagCount >= bagsBefore + 1 || worldThings.ContainerCount > 0, "5.8 Pack Drop creates/merges a real Ground Bag in WorldThingsModule");

        // Open the ground bag directly and take its contents through two-sided Search
        string bagId = worldThings.BuildSnapshot().Containers.First(c => c.Kind == WorldContainerKind.GroundBag && c.Items.Any(i => i.ItemCode == ItemCatalog.Bandage.Code)).Id;
        Check(screen.OpenWorldContainer(bagId) is null, "5.9 OpenWorldContainer opens ground bag on left side");
        Check(screen.OpenContainerId == bagId, "5.10 OpenContainerId reports ground bag id");
        // Putting items into a read-only ground bag must be refused
        int rationSlotNow = inventory.Held().First(s => s.Item == ItemCatalog.Ration).Slot;
        string rationKeyNow = screen.Search.Mine.Places[rationSlotNow]!.Value.Lot.Key;
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = rationSlotNow, key = rationKeyNow }),
            PackInput(new { act = "put", own = false, place = 0, key = screen.Search.Open.Places[0]!.Value.Lot.Key, carries = rationKeyNow, dragged = true }),
        ]);
        Check(inventory.Held().Any(s => s.Slot == rationSlotNow && s.Item == ItemCatalog.Ration), "5.11 Putting items into read-only ground bag is refused");

        // Take Bandage back from Ground Bag -> succeeds
        int bagBandagePlace = Enumerable.Range(0, screen.Search.Open.Places.Count)
            .First(i => screen.Search.Open.Places[i]?.Lot.Item == ItemCatalog.Bandage.DefinitionId);
        string bagBandageKey = screen.Search.Open.Places[bagBandagePlace]!.Value.Lot.Key;
        screen.HandleInput([
            PackInput(new { act = "pick", own = false, place = bagBandagePlace, key = bagBandageKey }),
            PackInput(new { act = "put", own = true, place = 27, key = (string?)null, carries = bagBandageKey, dragged = true }),
        ]);
        Check(inventory.Held().Any(s => s.Slot == 27 && s.Item == ItemCatalog.Bandage && s.Count == 3),
            "5.12 Dragging Bandage back from Ground Bag puts it into pack slot 27");

        // Placed Chest (TakesIn = true): put Ration in and verify chest holds it
        BlockEntityIndex chestEntities = new();
        chestEntities.Place(BlockEntityKind.Container, new TerrainVoxelAddress(1, 10, 1));
        worldThings.SyncBuiltStructures(null, chestEntities);
        string chestId = WorldThingsModule.PlacedContainerId(new TerrainVoxelAddress(1, 10, 1));
        Check(screen.OpenWorldContainer(chestId) is null, "5.13 OpenWorldContainer opens PlacedContainer chest");
        int rationSlotChest = inventory.Held().First(s => s.Item == ItemCatalog.Ration).Slot;
        string rationKeyChest = screen.Search.Mine.Places[rationSlotChest]!.Value.Lot.Key;
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = rationSlotChest, key = rationKeyChest }),
            PackInput(new { act = "put", own = false, place = -1, key = (string?)null, carries = rationKeyChest, dragged = true }),
        ]);
        Check(worldThings.TryGetContainerInfo(chestId, out var chestInfo) && chestInfo.Items.Any(i => i.Item == ItemCatalog.Ration && i.Count == 2),
            "5.14 Dragging Ration into PlacedContainer chest stores it persistently");
        screen.CloseOpenSide();

        // =========================================================================
        // 6. Hotbar Arranging + HotbarPage (drag pack -> hotbar, bind action, swap, empty)
        // =========================================================================
        string hotbarJson = WriteHotbarJson();
        Check(hotbarJson.Contains("Hotbar", StringComparison.Ordinal), "6.1 HotbarPage writes Hotbar row while Pack is open");

        // Drag Bandage (slot 27) onto Hotbar place 4 (slot 3) via worlds.pack pick + worlds.hotbar put
        string bandageKey27 = screen.Search.Mine.Places[27]!.Value.Lot.Key;
        string? slot4BeforeBandage = screen.Arranging.KeyOf(0, 4);
        screen.HandleInput([
            PackInput(new { act = "pick", own = true, place = 27, key = bandageKey27 }),
            HotbarInput(new { act = "put", row = 0, place = 4, key = slot4BeforeBandage, carries = bandageKey27 }),
        ]);
        Check(inventory.Held().Any(s => s.Slot == 3 && s.Item == ItemCatalog.Bandage && s.Count == 3),
            "6.2 Dragging Bandage from Pack slot 27 onto Hotbar 4 moves it into hotbar slot 3");

        // Bind Action: Rest onto Hotbar place 5 (slot 4, currently holding Frontier Blade -> auto-relocates Blade to pack >= 9!)
        Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "arrange-bind", Other: "action:rest")) is null,
            "6.3 arrange-bind puts Rest request in hand");
        Check(screen.IsArrangingHotbar, "6.4 Arranging is open with Rest in hand");
        string restKey = screen.Arranging.Carried!.Key;
        string? slot5BeforeRest = screen.Arranging.KeyOf(0, 5);
        screen.HandleInput([HotbarInput(new { act = "put", row = 0, place = 5, key = slot5BeforeRest, carries = restKey })]);
        Check(actions.SnapshotExplicitBindings().TryGetValue(4, out Asked boundRest) && boundRest.Do == "rest",
            "6.5 Dropping Rest onto Hotbar 5 persists explicit binding in PlayerActionModule");
        Check(inventory.Held().Any(s => s.Slot >= InventorySlots.HotbarSlots && s.Item == ItemCatalog.Blade),
            "6.5b Dropping Rest onto occupied Hotbar 5 relocates Frontier Blade into a free pack slot (>= 9)");

        // Swap Hotbar place 4 (Bandage item) with Hotbar place 5 (Rest action) via HotbarPage pick + put
        string slot4Key = screen.Arranging.KeyOf(0, 4)!;
        string slot5Key = screen.Arranging.KeyOf(0, 5)!;
        screen.HandleInput([
            HotbarInput(new { act = "pick", row = 0, place = 4, key = slot4Key }),
            HotbarInput(new { act = "put", row = 0, place = 5, key = slot5Key, carries = slot4Key }),
        ]);
        Check(inventory.Held().Any(s => s.Slot == 4 && s.Item == ItemCatalog.Bandage),
            "6.6 Swapping Hotbar 4 (item) and Hotbar 5 (action) moves Bandage into slot 4");
        Check(actions.SnapshotExplicitBindings().TryGetValue(3, out Asked swappedRest) && swappedRest.Do == "rest",
            "6.7 Swapping Hotbar 4 (item) and Hotbar 5 (action) moves Rest binding into slot 3");

        // Empty Hotbar place 5 (Bandage) -> moves Bandage off the hotbar into a free pack slot >= 9!
        string slot5AfterSwap = screen.Arranging.KeyOf(0, 5)!;
        screen.HandleInput([HotbarInput(new { act = "empty", row = 0, place = 5, key = slot5AfterSwap })]);
        Check(!inventory.Held().Any(s => s.Slot == 4), "6.8 Emptying Hotbar 5 vacates hotbar slot 4");
        Check(inventory.Held().Any(s => s.Slot >= InventorySlots.HotbarSlots && s.Item == ItemCatalog.Bandage),
            "6.9 Emptied Bandage moves cleanly into a free pack slot (>= 9)");
        screen.HandleInput([HotbarInput(new { act = "close" })]);

        // =========================================================================
        // 7. Stale-target protection (#12779) on PackPage and HotbarPage
        // =========================================================================
        int testSlot = inventory.Held().First(s => s.Item == ItemCatalog.Bandage).Slot;
        string staleBandageKey = screen.Search.Mine.Places[testSlot]!.Value.Lot.Key;
        // Mutate slot behind the UI's back: remove Bandage and grant Meat into the same slot
        inventory.Drop(testSlot, 3, ItemCatalog.Bandage.Id);
        inventory.Grant("meat", 2);
        int meatSlot = inventory.Held().First(s => s.Item == ItemCatalog.Meat).Slot;
        if (meatSlot != testSlot) inventory.Move(meatSlot, testSlot, 0, ItemCatalog.Meat.Id);
        screen.Update();

        // Attempting to pick or drop using the stale Bandage key must REFUSE without touching Meat!
        screen.HandleInput([PackInput(new { act = "pick", own = true, place = testSlot, key = staleBandageKey })]);
        Check(screen.Search.Carried is null, "7.1 Stale key pick is refused without picking up Meat (#12779)");
        Check(inventory.Held().Any(s => s.Slot == testSlot && s.Item == ItemCatalog.Meat && s.Count == 2),
            "7.2 Meat in mutated slot remains untouched after stale pick");

        // Stale key on HotbarPage empty refuses without clearing Rest binding on slot 3
        screen.HandleInput([HotbarInput(new { act = "empty", row = 0, place = 4, key = "stale-key" })]);
        Check(actions.SnapshotExplicitBindings().TryGetValue(3, out Asked stillRest) && stillRest.Do == "rest",
            "7.3 Stale key empty on HotbarPage leaves Rest binding untouched (#12779)");

        // =========================================================================
        // 8. R13110-1: Controller/keyboard `another` selects secondary verb (Drop) on Ration without eating it
        // =========================================================================
        inventory.Grant("ration", 2);
        screen.Update();
        int foodSlot = inventory.Held().First(s => s.Item == ItemCatalog.Ration).Slot;
        string foodKey = screen.Search.Mine.Places[foodSlot]!.Value.Lot.Key;
        // Move cursor onto Ration and verify primary offered verb is Eat (index 0) and secondary is Drop (index 1).
        screen.HandleInput([PackInput(new { act = "choose", own = true, place = foodSlot, key = foodKey })]);
        Check(screen.Search.Offered.Count >= 2, "8.1 Ration offers at least two pack verbs (Eat and Drop)");
        Check(screen.Search.Offered[screen.Search.Doing].Verb == WanderingPackScreen.EatVerb,
            $"8.2 Ration default selected verb is Eat (got '{screen.Search.Offered[screen.Search.Doing].Verb.Name}')");

        // Record satiety & ground bag count, then cycle with `another` (controller View / keyboard Q) and invoke `use` (X / E).
        double satietyBefore = survival.State.Satiety;
        int rationBagsBefore = worldThings.BuildSnapshot().Containers
            .Where(c => c.Kind == WorldContainerKind.GroundBag)
            .Sum(c => c.Items.Where(i => i.ItemCode == ItemCatalog.Ration.Code).Sum(i => i.Count));
        Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "another", Count: 1)) is null,
            "8.3 pack-nav another advances selected verb");
        Check(screen.Search.Offered[screen.Search.Doing].Verb == WanderingPackScreen.DropVerb,
            $"8.4 After another, selected verb is Drop (got '{screen.Search.Offered[screen.Search.Doing].Verb.Name}')");
        Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use")) is null,
            "8.5 pack-nav use executes Drop on Ration");

        int rationBagsAfter = worldThings.BuildSnapshot().Containers
            .Where(c => c.Kind == WorldContainerKind.GroundBag)
            .Sum(c => c.Items.Where(i => i.ItemCode == ItemCatalog.Ration.Code).Sum(i => i.Count));
        Check(rationBagsAfter >= rationBagsBefore + 2,
            $"8.6 Dropped Ration landed in Ground Bag ({rationBagsBefore} -> {rationBagsAfter})");
        Check(Math.Abs(survival.State.Satiety - satietyBefore) < 0.001d,
            $"8.7 Ration was dropped without being eaten (Satiety {satietyBefore:F2} -> {survival.State.Satiety:F2})");

        // =========================================================================
        // 9. R13110-2: Every CatalogItem maps to a real PNG in content/game/pictures/ and projects via PackPage & HotbarPage
        // =========================================================================
        int missingPictures = 0;
        foreach (CatalogItem catalogItem in ItemCatalog.All)
        {
            string rel = WanderingPackScreen.PictureForItem(catalogItem);
            string full = Path.Combine(contentRoot, rel);
            if (!File.Exists(full))
                missingPictures++;
        }
        Check(missingPictures == 0, $"9.1 All {ItemCatalog.All.Count} CatalogItems have staged PNG files under content/game/pictures/ (missing={missingPictures})");

        // Close and reopen Sled with a fresh PackPage/HotbarPage projection (or verify Pictures.AddressOf via fresh write after revision bump).
        inventory.Grant("ration", 1);
        holdings.Stow(ItemCatalog.Torch, 1);
        Check(screen.OpenSled() is null, "9.2 OpenSled succeeds for picture projection check");
        string fullPackPicJson = WritePackJson();
        string fullHotbarPicJson = WriteHotbarJson();
        Check(fullPackPicJson.Contains("pictures/ration.png", StringComparison.Ordinal),
            "9.3 PackPage projects non-empty picture URL for pack item (ration.png)");
        Check(fullPackPicJson.Contains("pictures/hatchet.png", StringComparison.Ordinal),
            "9.4 PackPage projects non-empty picture URL for worn gear item (hatchet.png)");
        Check(fullPackPicJson.Contains("pictures/torch.png", StringComparison.Ordinal),
            "9.5 PackPage projects non-empty picture URL for open container / sled item (torch.png)");
        Check(fullHotbarPicJson.Contains("pictures/", StringComparison.Ordinal),
            "9.6 HotbarPage projects non-empty picture URL for hotbar item slot");

        // =========================================================================
        // 10. Bucket B5 (#13113): Two-sided Pack & Shop counter transfers, pricing, and stolen-mark preservation
        // =========================================================================
        Settlement syntheticPort = new("Port Lee", SettlementKind.Port, 0, 0, 0, SettlementReason.Mouth, 1)
        {
            Capital = true,
            Walked = true,
            Ground = TownGround.Stood(SettlementKind.Port, "town:Port Lee", 0, 0, 1, 0, 10d),
        };
        TownSite portSite = new(
            syntheticPort,
            new TownPlan("test-port", 2, 2, [], BlockSide.South, 0, new Dictionary<(int, int, string), string>())
            {
                Kind = SettlementKind.Port,
                Wealth = Wealth.Rich,
                Fortune = Fortune.Thriving,
            },
            new TownFrame(0, 10, 0, 1, 0),
            "port",
            new Dictionary<string, string>
            {
                [TradeCatalog.ProvisionerService] = "Harbour Stores",
                [TradeCatalog.GoodsService] = "The Net Loft",
            },
            []);

        trade.SetPurseCoins(crowns: 1UL, silvers: 0UL, coppers: 0UL);
        Check(screen.OpenShop(portSite, TradeCatalog.ProvisionerService) is null, "10.1 OpenShop opens town counter beside Pack");
        string shopJson = WritePackJson();
        Check(shopJson.Contains("Harbour Stores", StringComparison.Ordinal) && shopJson.Contains("Counter", StringComparison.Ordinal),
            "10.2 PackPage projects counter title on left side");
        Check(shopJson.Contains("Till ", StringComparison.Ordinal) && shopJson.Contains("Purse ", StringComparison.Ordinal),
            "10.3 PackPage projects Till and Purse balances in header");
        Check(shopJson.Contains("Buy ", StringComparison.Ordinal) && shopJson.Contains("Sell ", StringComparison.Ordinal),
            "10.4 PackPage projects Buy prices on counter and Sell prices on pack");

        // Buy 1 item from the counter side through shared PackScreen (Pick -> Switch side -> Put/Take).
        ulong purseBeforeBuy = trade.PurseCopper;
        int packItemsBeforeBuy = holdings.Held().Sum(s => s.Count);
        screen.Search.Turn(); // move cursor to open shop side if on own
        if (screen.Search.OnOwn) screen.Search.Turn();
        Check(!screen.Search.OnOwn && screen.Search.Line is not null, "10.5 Cursor lands on counter stock line");
        string? buyRefusal = screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
        Check(buyRefusal is null,
            $"10.6 Taking from counter executes atomic Buy through WanderingTradeModule (refusal={buyRefusal ?? "none"}, lastSaid={screen.LastSaid}, packLoad={holdings.PackLoad}, purse={trade.PurseCopper}, many={screen.Search.Many})");
        Check(trade.PurseCopper < purseBeforeBuy && holdings.Held().Sum(s => s.Count) > packItemsBeforeBuy,
            $"10.7 Buy deducted purse ({purseBeforeBuy} -> {trade.PurseCopper}) and delivered goods to pack");

        // Stealing marks goods "Not yours", keeps mark across pack slot move, and refuses sale onto counter.
        TradeOutcome stolen = trade.Steal(portSite, TradeCatalog.GoodsService, ItemCatalog.Bandage, 2);
        Check(stolen.Succeeded, "10.8 Steal adds marked bandages to pack");
        Check(!trade.Unsaved, "10.8b Trade is clean right after steal saves immediately (R13113-1)");
        int stolenSlot = holdings.Held().First(s => s.Item == ItemCatalog.Bandage && trade.IsPackSlotNotYours(s.Slot)).Slot;
        int emptyDest = Enumerable.Range(0, InventorySlots.Count).First(i => !holdings.Held().Any(s => s.Slot == i));
        string movedOutcome = inventory.Move(stolenSlot, emptyDest, 0);
        Check(movedOutcome.StartsWith("moved ", StringComparison.Ordinal), $"10.9 Moving stolen stack to empty slot succeeds ({movedOutcome})");
        Check(!trade.IsPackSlotNotYours(stolenSlot) && trade.IsPackSlotNotYours(emptyDest),
            "10.10 Ownership mark moves with the stolen stack (no slot-move laundering)");
        Check(trade.Unsaved, "10.10b Moving stolen stack dirties WanderingTradeModule.Unsaved (R13113-1)");
        Check(holdings.SaveIfUnsaved() && trade.SaveIfUnsaved(),
            "10.10c SaveIfUnsaved persists moved pack slot ownership mark (R13113-1)");

        // Reload check for R13113-1 (verifying SaveIfUnsaved saved the moved slot, NOT the old slot!)
        {
            Holdings reloadedHoldings = new(engine, store, terrain.SaveIdentity);
            using WanderingTradeModule reloadedTrade = new(engine, store, terrain.SaveIdentity, reloadedHoldings, () => tradeHours);
            reloadedHoldings.Start();
            reloadedTrade.Start();
            Check(!reloadedTrade.IsPackSlotNotYours(stolenSlot) && reloadedTrade.IsPackSlotNotYours(emptyDest),
                "10.10d Reloaded moved stack keeps mark on emptyDest and leaves old stolenSlot clean (R13113-1)");
            Check(!reloadedTrade.Sell(portSite, TradeCatalog.GoodsService, ItemCatalog.Bandage, 1, sourcePackSlot: emptyDest).Succeeded,
                "10.10e Reloaded moved stolen stack remains unsellable (R13113-1)");
        }

        Check(screen.OpenShop(portSite, TradeCatalog.GoodsService) is null, "10.11 Reopen Goods counter");
        string stolenPackJson = WritePackJson();
        Check(stolenPackJson.Contains("Not yours", StringComparison.Ordinal),
            "10.12 PackPage shows 'Not yours' ownership warning on stolen pack stack");

        // =========================================================================
        // 11. Ownership preservation on half-stack splits, mixed-owner protection, sled, and worn gear (#13113 R13113-2, R13113-3)
        // =========================================================================
        // Ensure we have 2 honest bandages in a separate slot alongside our 2 stolen bandages in emptyDest!
        Check(screen.OpenPack() is null, "11.1 Open Pack for half-stack & mixed-owner ownership navigation");
        int honestBandageSlot = Enumerable.Range(0, InventorySlots.Count).First(i => !holdings.Held().Any(s => s.Slot == i));
        holdings.Change(edit => { holdings.Give(edit, new SlotChange(honestBandageSlot, ItemCatalog.Bandage, 2)); return null; });
        Check(!trade.IsPackSlotNotYours(honestBandageSlot), "11.2 Honest bandages start unmarked");

        // Helper to move Pack cursor via ordinary HandlePackNav("go") steps onto a target pack slot (9 columns per row).
        void NavigatePackCursorTo(int targetSlot)
        {
            if (!screen.Search.OnOwn)
                screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
            for (int guard = 0; guard < 40 && screen.Search.Chosen != targetSlot; guard++)
            {
                int cur = Math.Max(0, screen.Search.Chosen);
                int curRow = cur / 9, curCol = cur % 9;
                int dstRow = targetSlot / 9, dstCol = targetSlot % 9;
                int dx = Math.Sign(dstCol - curCol);
                int dy = dx == 0 ? Math.Sign(dstRow - curRow) : 0;
                screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Size1: dx, Size2: dy, Name: "go"));
            }
            Check(screen.Search.OnOwn && screen.Search.Chosen == targetSlot,
                $"Pack cursor reached slot {targetSlot} (chosen={screen.Search.Chosen})");
        }

        // R13113-3a: Pick up HALF of the 2 stolen bandages via Pack navigation and put it in an empty pack slot!
        int splitTargetSlot = Enumerable.Range(0, InventorySlots.Count).First(i => !holdings.Held().Any(s => s.Slot == i));
        screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "open-pack"));
        NavigatePackCursorTo(emptyDest);
        Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "pick", Count: 1)) is null,
            "11.3 PickUp(half: true) picks up half of the 2 stolen bandages via Pack navigation (R13113-3)");
        NavigatePackCursorTo(splitTargetSlot);
        Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "pick", Count: 0)) is null,
            "11.4 Putting down half of stolen bandages into empty slot succeeds via Pack navigation (R13113-3)");
        Check(holdings.Held().Any(s => s.Slot == emptyDest && s.Item == ItemCatalog.Bandage && s.Count == 1),
            "11.5 Source slot retains 1 stolen bandage after half-stack split (R13113-3)");
        Check(holdings.Held().Any(s => s.Slot == splitTargetSlot && s.Item == ItemCatalog.Bandage && s.Count == 1),
            "11.6 Destination slot holds 1 stolen bandage after half-stack split (R13113-3)");
        Check(trade.IsPackSlotNotYours(emptyDest) && trade.IsPackSlotNotYours(splitTargetSlot),
            "11.7 BOTH halves of split stolen bandages remain marked not yours (R13113-3)");
        Check(!trade.Sell(portSite, TradeCatalog.GoodsService, ItemCatalog.Bandage, 1, sourcePackSlot: emptyDest).Succeeded
            && !trade.Sell(portSite, TradeCatalog.GoodsService, ItemCatalog.Bandage, 1, sourcePackSlot: splitTargetSlot).Succeeded,
            "11.8 BOTH halves of split stolen bandages are refused at the shop counter (R13113-3)");

        // R13113-3b: Dropping a stolen bandage onto an honest bandage stack through Pack navigation NEVER merges unlike owners!
        NavigatePackCursorTo(splitTargetSlot);
        Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "pick", Count: 0)) is null,
            "11.9 Pick up 1 stolen bandage from splitTargetSlot");
        NavigatePackCursorTo(honestBandageSlot);
        screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "pick", Count: 0));
        int totalStolenBandages = holdings.Held().Where(s => s.Item == ItemCatalog.Bandage && trade.IsPackSlotNotYours(s.Slot)).Sum(s => s.Count);
        int totalHonestBandages = holdings.Held().Where(s => s.Item == ItemCatalog.Bandage && !trade.IsPackSlotNotYours(s.Slot)).Sum(s => s.Count);
        Check(totalStolenBandages == 2 && totalHonestBandages == 2,
            $"11.10 Dropping stolen onto honest never merges or taints owners (stolen={totalStolenBandages}, honest={totalHonestBandages}, R13113-3)");

        // Also test partial-stack drop of stolen bandage onto honest bandage -> refused cleanly!
        int stolenSlotNow = holdings.Held().First(s => s.Item == ItemCatalog.Bandage && trade.IsPackSlotNotYours(s.Slot)).Slot;
        int otherStolenSlot = holdings.Held().Last(s => s.Item == ItemCatalog.Bandage && trade.IsPackSlotNotYours(s.Slot)).Slot;
        // Rejoin the two stolen halves (same owner!) into one stack of 2 first.
        inventory.Move(otherStolenSlot, stolenSlotNow, 0);
        int honestSlotNow = holdings.Held().First(s => s.Item == ItemCatalog.Bandage && !trade.IsPackSlotNotYours(s.Slot)).Slot;
        NavigatePackCursorTo(stolenSlotNow);
        Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "pick", Count: 1)) is null,
            "11.11 Pick up half of rejoined 2 stolen bandages");
        NavigatePackCursorTo(honestSlotNow);
        string? mixedRefusal = screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "pick", Count: 0));
        Check(mixedRefusal is not null, $"11.12 Dropping half-stack of stolen bandage onto honest stack is refused ({mixedRefusal ?? "none"}, R13113-3)");
        screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "back")); // let go of carried half
        Check(holdings.Held().Where(s => s.Item == ItemCatalog.Bandage && trade.IsPackSlotNotYours(s.Slot)).Sum(s => s.Count) == 2
            && holdings.Held().Where(s => s.Item == ItemCatalog.Bandage && !trade.IsPackSlotNotYours(s.Slot)).Sum(s => s.Count) == 2,
            "11.13 Both stacks remain intact and unmerged after mixed-owner refusal (R13113-3)");

        // R13113-4: Choosing Drop in Pack on a marked stolen stack refuses without losing quantity or mark!
        NavigatePackCursorTo(stolenSlotNow);
        int bagsBeforeMarkedDrop = worldThings.BuildSnapshot().Containers.Count(c => c.Kind == WorldContainerKind.GroundBag);
        for (int cycle = 0; cycle < 4 && screen.Search.Offered.Count > 0 && screen.Search.Offered[screen.Search.Doing].Verb != WanderingPackScreen.DropVerb; cycle++)
            screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "another", Count: 1));
        Check(screen.Search.Offered.Count > 0 && screen.Search.Offered[screen.Search.Doing].Verb == WanderingPackScreen.DropVerb,
            "11.13b Selected verb on stolen bandage slot is Drop (R13113-4)");
        string? dropMarkedRefusal = screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
        Check(dropMarkedRefusal is not null && dropMarkedRefusal.Contains("not yours", StringComparison.OrdinalIgnoreCase) || dropMarkedRefusal is not null && dropMarkedRefusal.Contains("aren't yours", StringComparison.OrdinalIgnoreCase),
            $"11.13c Pack Drop refuses marked stolen stack ({dropMarkedRefusal ?? "none"}, R13113-4)");
        Check(holdings.Held().Any(s => s.Slot == stolenSlotNow && s.Item == ItemCatalog.Bandage && s.Count == 2)
            && trade.IsPackSlotNotYours(stolenSlotNow),
            "11.13d Refused marked Pack Drop leaves pack quantity (2) and ownership mark untouched (R13113-4)");
        Check(worldThings.BuildSnapshot().Containers.Count(c => c.Kind == WorldContainerKind.GroundBag) == bagsBeforeMarkedDrop,
            "11.13e Refused marked Pack Drop spawns no unmarked ground bag (R13113-4)");

        // R13113-2a & R13113-2b: Stow stolen bandages on sled AND steal+equip wearable Hat -> SaveIfUnsaved -> reload -> take from sled & unequip -> BOTH remain unsellable!
        string stowMsg = inventory.TransferSlotToSled(stolenSlotNow, ItemCatalog.Bandage, 2, out int stowedCount);
        Check(stowedCount == 2, $"11.14 TransferSlotToSled stowed 2 stolen bandages ({stowMsg}, R13113-2)");
        Check(trade.Unsaved, "11.15 Stowing stolen bandages dirties WanderingTradeModule.Unsaved (R13113-1, R13113-2)");

        TradeOutcome stolenHat = trade.Steal(portSite, TradeCatalog.GoodsService, ItemCatalog.Hat, 1);
        Check(stolenHat.Succeeded, $"11.16 Steal Waxed Field Hat succeeds ({stolenHat.Message})");
        int stolenHatSlot = holdings.Held().First(s => s.Item == ItemCatalog.Hat && trade.IsPackSlotNotYours(s.Slot)).Slot;
        string equipMsg = inventory.Equip(stolenHatSlot, EquipmentSlot.Head);
        Check(holdings.Worn.TryGetValue(EquipmentSlot.Head, out CatalogItem? wornHat) && wornHat == ItemCatalog.Hat,
            $"11.17 Equipping stolen hat moves it to Head slot ({equipMsg}, R13113-2)");
        Check(trade.IsWornSlotNotYours(EquipmentSlot.Head) && !trade.IsPackSlotNotYours(stolenHatSlot),
            "11.18 Ownership mark moves from pack slot onto worn Head slot (R13113-2)");
        Check(trade.Unsaved, "11.19 Equipping stolen hat dirties WanderingTradeModule.Unsaved (R13113-1, R13113-2)");
        Check(holdings.SaveIfUnsaved() && trade.SaveIfUnsaved(),
            "11.20 SaveIfUnsaved persists both sled and worn ownership marks (R13113-1, R13113-2)");

        int returnSledSlot = Enumerable.Range(0, InventorySlots.Count).First(i => i != stolenSlotNow && !holdings.Held().Any(s => s.Slot == i));
        {
            Holdings reloadedHoldings = new(engine, store, terrain.SaveIdentity);
            using WanderingTradeModule reloadedTrade = new(engine, store, terrain.SaveIdentity, reloadedHoldings, () => tradeHours);
            using InventoryModule reloadedInventory = new(reloadedHoldings, 987654321UL, player, discovery, survival, ui, new Cues());
            reloadedHoldings.Start();
            reloadedInventory.Start();
            reloadedTrade.Start();

            // Trying to take stolen sled bandages onto occupied honest bandage slot MUST be refused!
            string mixSledMsg = reloadedInventory.TransferFromSledToSlot(ItemCatalog.Bandage, 1, honestSlotNow, out int mixSledMoved);
            Check(mixSledMoved == 0, $"11.21 Taking stolen sled bandages onto honest pack stack is refused ({mixSledMsg}, R13113-2)");

            string takeSledMsg = reloadedInventory.TransferFromSledToSlot(ItemCatalog.Bandage, 2, returnSledSlot, out int takenSledCount);
            Check(takenSledCount == 2, $"11.22 Taking stolen bandages back from sled into empty slot {returnSledSlot} succeeds ({takeSledMsg}, R13113-2)");
            Check(reloadedTrade.IsPackSlotNotYours(returnSledSlot),
                "11.23 Stolen bandages returned from sled after save/reload remain marked not yours (R13113-2)");
            Check(!reloadedTrade.Sell(portSite, TradeCatalog.GoodsService, ItemCatalog.Bandage, 1, sourcePackSlot: returnSledSlot).Succeeded,
                "11.24 Stolen bandages returned from sled after save/reload remain unsellable (R13113-2)");

            Check(reloadedTrade.IsWornSlotNotYours(EquipmentSlot.Head),
                "11.25 Reloaded worn stolen hat keeps its ownership mark (R13113-2)");
            string unequipMsg = reloadedInventory.Unequip(EquipmentSlot.Head, -1, out int unequippedSlot);
            Check(unequippedSlot >= 0, $"11.26 Unequipping stolen hat succeeds ({unequipMsg}, slot={unequippedSlot}, R13113-2)");
            Check(!reloadedTrade.IsWornSlotNotYours(EquipmentSlot.Head) && reloadedTrade.IsPackSlotNotYours(unequippedSlot),
                "11.27 Unequipped stolen hat carries ownership mark back to pack slot (R13113-2)");
            Check(!reloadedTrade.Sell(portSite, TradeCatalog.GoodsService, ItemCatalog.Hat, 1, sourcePackSlot: unequippedSlot).Succeeded,
                "11.28 Unequipped stolen hat remains unsellable after equip/save/reload/unequip (R13113-2)");
        }

        // =========================================================================
        // 12. Live shop attendance across before-dispatch, walk, arrival, and night sleep + independent door (#13114 R13114-1)
        // =========================================================================
        {
            const ulong LiveSeed = 19UL;
            const double FlatY = 10d;
            static double FlatGround(double _, double __) => FlatY;

            TownContent liveTowns = TownContent.Read(productContent);
            TownCulture liveCulture = TownCulture.Read(productContent.ReadText("culture/catalog.json"));
            PeopleCatalog livePeople = PeopleCatalog.Read(productContent, liveCulture);

            Settlement livePort = new("Port Lee", SettlementKind.Port, -183_800, 133_400, 0, SettlementReason.Mouth, 1)
            {
                Capital = true,
                Walked = true,
                Ground = TownGround.Stood(SettlementKind.Port, "town:Port Lee", -183_800, 133_400, 1, 0, FlatY) with { WheelWater = ulong.MaxValue },
            };
            TownSite liveSite = TownSite.For(livePort, liveTowns, FlatGround)!;
            TownRoster liveRoster = TownPopulation.Resolve(LiveSeed, liveSite, liveTowns, "valley:Port Lee", liveCulture, livePeople);
            PersonRecord prov = WorldNotables.ResolveServiceKeeper(liveRoster, TradeCatalog.ProvisionerService)!;
            Vector3 townOrigin = new((float)liveSite.Frame.X, 0f, (float)liveSite.Frame.Z);
            Vector3 townArrival = new((float)liveSite.Arrival.X, (float)FlatY, (float)liveSite.Arrival.Z);

            SpatialSession townSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            {
                TownCollision townCol = new(productContent);
                List<StaticMeshAsset> assets = [];
                List<Vector3> verts = [];
                List<Triangle> tris = [];
                List<StaticMeshInstance> insts = [];
                const float PadThick = 2f;
                float padHalf = (float)(liveSite.Settlement.Ground.ReachMetres + 32.0);
                List<TownSolid> colSolids =
                [
                    new TownSolid(TownCollision.Box, (liveSite.Frame.X, FlatY - (PadThick * 0.5), liveSite.Frame.Z), Quaternion.Identity,
                        new Vector3(padHalf * 2f, PadThick, padHalf * 2f)),
                ];
                foreach (StoodPiece piece in TownStanding.Pieces(liveSite, liveTowns.Kit, 0))
                    colSolids.Add(new TownSolid(piece.Kit.Mesh, piece.Origin, piece.Turn));
                foreach (StoodPiece edge in TownStanding.Edges(liveSite, liveTowns.Kit, 0))
                    colSolids.Add(new TownSolid(edge.Kit.Mesh, edge.Origin, edge.Turn));
                townCol.Add(colSolids, assets, verts, tris, insts);
                for (int i = 0; i < insts.Count; i++)
                    insts[i] = insts[i] with { Transform = insts[i].Transform with { Translation = insts[i].Transform.Translation - townOrigin } };
                engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(townSession, assets.ToArray(), verts.ToArray(), tris.ToArray(), insts.ToArray()));
            }
            WorldFrame townFrame = new();
            townFrame.Commit((long)townOrigin.X, (long)townOrigin.Y, (long)townOrigin.Z);
            TownPresence townPresence = new(engine, liveTowns, townFrame, FlatGround);
            townPresence.Follow([liveSite], liveSite.Frame.X + 1, liveSite.Frame.Z);

            TownPeopleNavigation townNav = new(engine, townSession, w => w - townOrigin, l => l + townOrigin, FlatGround);
            TownActors townActors = new();
            TownPeopleSim peopleSim = new(liveTowns, livePeople, townNav, FlatGround, townActors.Folk, maxRoutePlansPerUpdate: 1);

            bool ProvAttended() =>
                WorldNotables.ResolveServiceKeeper(
                    liveRoster,
                    TradeCatalog.ProvisionerService,
                    p => townActors.Folk.IsDown(p) || !peopleSim.IsKeeperAttending(p.Id)) is not null;

            TownUiFacts townLatest = default;
            TownModule liveTown = new(engine, liveTowns, f => townLatest = f)
            {
                ConditionsNow = s => new(false, false, s.Port),
                KeeperName = (_, svc) => (WorldNotables.ResolveServiceKeeper(liveRoster, svc, p => townActors.Folk.IsDown(p) || !peopleSim.IsKeeperAttending(p.Id))
                    ?? WorldNotables.ResolveServiceKeeper(liveRoster, svc))?.FullName,
                IsServiceAttended = (_, svc) => WorldNotables.ResolveServiceKeeper(liveRoster, svc, p => townActors.Folk.IsDown(p) || !peopleSim.IsKeeperAttending(p.Id)) is not null,
            };
            liveTown.Stand(townPresence, townFrame);

            // Place an independent swinging doorway in clear air above the ground (mirrors a door standing near the shop).
            BuildPieceSet doorPieces = new();
            int doorGridY = (int)Math.Ceiling(Math.Max(terrain.GroundAt(0, 0), terrain.GroundAt(0, -2)) * 4d) + 8;
            float doorWorldY = doorGridY * 0.25f;
            PlacedPiece shopDoor = new(PieceKind.Doorway, PieceMaterial.Timber, 0, doorGridY, -8, Turn: 0);
            doorPieces.Add(shopDoor);
            string doorId = WorldThingsModule.PieceDoorId(shopDoor);
            worldThings.SyncBuiltStructures(doorPieces, null);
            Check(worldThings.DoorCount >= 1 && !worldThings.IsDoorOpen(doorId), "12.0 Independent swinging door starts shut");

            void SyncKeeperDynamicThing()
            {
                List<DynamicWorldThing> dynamics = [];
                if (ProvAttended())
                {
                    PlacedService p = townPresence.Services.First(s => s.Service == TradeCatalog.ProvisionerService);
                    dynamics.Add(new DynamicWorldThing(
                        Id: $"keeper:{p.Service}:{p.Id}",
                        Action: "talk",
                        Label: $"Talk to {liveTown.KeeperDisplayName(p)}",
                        Detail: p.Name,
                        LocalPosition: new Vector3(2f, 11.5f, -2f),
                        ReachMetres: 3.8f,
                        HalfExtents: new Vector3(0.55f, 0.95f, 0.55f),
                        Run: () => "ok"));
                }
                worldThings.SyncDynamicThings(dynamics);
            }

            TownAnchorSet townAnchors = TownAnchors.Build(liveSite, liveTowns, 0);
            int jitter = PeopleSchedulePolicy.EvaluateComponents(
                LiveSeed, prov, townAnchors, livePeople, new WorldTime(2, 7.0 / 24.0), EnvironmentChannels.Clear, PeopleShelterElapsed.Settled).UsualDay.JitterMinutes;
            int workMinute = 450 + jitter;
            int startMinute = workMinute - 3;

            WorldTime clock = new(Day: 2, DayFraction: startMinute / 1440.0);
            peopleSim.Update(liveSite, _ => liveRoster, clock, EnvironmentChannels.Clear, townArrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
            Townsperson provLive = townActors.Townspeople().Single(p => p.Person.Id == prov.Id);
            Townsperson earlier = townActors.Townspeople().First(p => p.Person.Id != prov.Id && p.State == TownPersonState.Anchored);
            TownAnchor farSpot = peopleSim.ActiveAnchors!.All
                .Where(a => a.Kind is TownAnchorKind.MarketSpot or TownAnchorKind.StreetStroll or TownAnchorKind.Quay)
                .OrderByDescending(a => Math.Pow(a.WorldPos.X - earlier.WorldPos.X, 2) + Math.Pow(a.WorldPos.Z - earlier.WorldPos.Z, 2))
                .First();

            for (int m = startMinute + 1; m < workMinute; m++)
            {
                clock = new WorldTime(Day: 2, DayFraction: m / 1440.0);
                peopleSim.Update(liveSite, _ => liveRoster, clock, EnvironmentChannels.Clear, townArrival, collisionRevision: 1, deltaSeconds: 0.05, enforceRange: false);
            }
            peopleSim.BeginErrand(earlier.Person.Id, "block-dispatch", "block-dispatch", farSpot, indoors: false, durationSeconds: 60d);
            clock = new WorldTime(Day: 2, DayFraction: workMinute / 1440.0);
            peopleSim.Update(liveSite, _ => liveRoster, clock, EnvironmentChannels.Clear, townArrival, collisionRevision: 1, deltaSeconds: 0.05, enforceRange: false);

            // 12a. Before dispatch: Reasons already says 'work', yet OpenShop & Buy refuse and keeper dynamic thing is absent!
            Check(peopleSim.BeingOf(prov.Id)?.Stay.Does == "work" && provLive.State == TownPersonState.Anchored && provLive.Activity != "work",
                "12.1 Provisioner is awaiting dispatch while Reasons already says work (#13114 R13114-1)");
            Check(screen.OpenShop(liveSite, TradeCatalog.ProvisionerService, ProvAttended) is not null,
                "12.2 OpenShop refuses trade before keeper dispatch (#13114 R13114-1)");
            Check(!trade.Buy(liveSite, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1, keeperAtCounter: ProvAttended).Succeeded,
                "12.3 Direct Buy refuses before keeper dispatch (#13114 R13114-1)");
            SyncKeeperDynamicThing();
            Check(!worldThings.Things.TryGet($"keeper:{TradeCatalog.ProvisionerService}:{townPresence.Services.First(s => s.Service == TradeCatalog.ProvisionerService).Id}", out RustyWorlds.Handling.Usable _),
                "12.4 Unified E omits unattended keeper before dispatch (#13114 R13114-1)");

            // 12b. During walk to work: OpenShop & Buy still refuse!
            for (int step = 0; step < liveRoster.People.Count + 10 && provLive.State != TownPersonState.Walking; step++)
            {
                clock = WorldClock.Advance(clock, 0.05);
                peopleSim.Update(liveSite, _ => liveRoster, clock, EnvironmentChannels.Clear, townArrival, collisionRevision: 1, deltaSeconds: 0.05, enforceRange: false);
            }
            Check(provLive.State == TownPersonState.Walking && provLive.Activity == "work",
                $"12.5 Provisioner is Walking to workpost (state={provLive.State}, act={provLive.Activity}, #13114 R13114-1)");
            Check(screen.OpenShop(liveSite, TradeCatalog.ProvisionerService, ProvAttended) is not null,
                "12.6 OpenShop refuses trade while keeper is Walking to workpost (#13114 R13114-1)");
            Check(!trade.Buy(liveSite, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1, keeperAtCounter: ProvAttended).Succeeded,
                "12.7 Direct Buy refuses while keeper is Walking to workpost (#13114 R13114-1)");

            // 12c. After arrival: OpenShop opens cleanly, Buy succeeds, and unified E registers keeper!
            for (int step = 0; step < 600 && provLive.State != TownPersonState.Anchored; step++)
            {
                clock = WorldClock.Advance(clock, 0.2);
                peopleSim.Update(liveSite, _ => liveRoster, clock, EnvironmentChannels.Clear, townArrival, collisionRevision: 1, deltaSeconds: 0.2, enforceRange: false);
            }
            Check(provLive.State == TownPersonState.Anchored && provLive.TargetAnchor.Kind == TownAnchorKind.Counter && ProvAttended(),
                "12.8 Provisioner arrived at Counter and is attending (#13114 R13114-1)");
            trade.SetPurseCoins(crowns: 2UL, silvers: 0UL, coppers: 0UL);
            Check(screen.OpenShop(liveSite, TradeCatalog.ProvisionerService, ProvAttended) is null,
                $"12.9 OpenShop succeeds after keeper arrives at Counter (lastSaid={screen.LastSaid}, #13114 R13114-1)");
            Check(trade.Buy(liveSite, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1, keeperAtCounter: ProvAttended).Succeeded,
                "12.10 Buy succeeds after keeper arrives at Counter (#13114 R13114-1)");
            SyncKeeperDynamicThing();
            string provThingId = $"keeper:{TradeCatalog.ProvisionerService}:{townPresence.Services.First(s => s.Service == TradeCatalog.ProvisionerService).Id}";
            Check(worldThings.Things.TryGet(provThingId, out RustyWorlds.Handling.Usable _),
                "12.11 Unified E registers keeper prompt once keeper arrives (#13114 R13114-1)");
            screen.CloseOpenSide();

            // 12d. While asleep at night (02:00): OpenShop & Buy refuse, keeper prompt disappears,
            //      AND independent swinging door still opens and shuts cleanly via WorldThingsModule!
            peopleSim.Update(liveSite, _ => liveRoster, new WorldTime(Day: 3, DayFraction: 2.0 / 24.0), EnvironmentChannels.Clear, townArrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
            Check(provLive.State == TownPersonState.IndoorsOffStage && !ProvAttended(),
                "12.12 Provisioner is asleep at 02:00 and not attending (#13114 R13114-1)");
            Check(screen.OpenShop(liveSite, TradeCatalog.ProvisionerService, ProvAttended) is not null,
                "12.13 OpenShop refuses trade while keeper sleeps (#13114 R13114-1)");
            Check(!trade.Buy(liveSite, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1, keeperAtCounter: ProvAttended).Succeeded,
                "12.14 Direct Buy refuses while keeper sleeps (#13114 R13114-1)");
            SyncKeeperDynamicThing();
            Check(!worldThings.Things.TryGet(provThingId, out RustyWorlds.Handling.Usable _),
                "12.15 Unified E removes sleeping keeper prompt (#13114 R13114-1)");

            // Independent swinging door remains usable while shopkeeper is asleep!
            Vector3 doorEye = new(0f, doorWorldY + 1.25f, 0f);
            worldThings.RefreshGaze(doorEye, -Vector3.UnitZ);
            string openedDoor = worldThings.UseThing(doorId, WorldThingsModule.OpenVerb.Name);
            Check(!openedDoor.StartsWith("refused:", StringComparison.Ordinal) && worldThings.IsDoorOpen(doorId),
                $"12.16 Independent swinging door opens cleanly while shopkeeper sleeps ({openedDoor}, #13114 R13114-1)");
            string shutDoor = worldThings.UseThing(doorId, WorldThingsModule.ShutVerb.Name);
            worldThings.Update(new ProductStep(1, 1, WorldThingsModule.DoorSwingSeconds + 0.1d));
            Check(!shutDoor.StartsWith("refused:", StringComparison.Ordinal) && !worldThings.IsDoorOpen(doorId),
                $"12.17 Independent swinging door shuts cleanly while shopkeeper sleeps ({shutDoor}, #13114 R13114-1)");

            // 12e. Attended-but-closed counter & live closing transition (17:59 -> 18:05 while keeper still attending, #13422 R13422-1):
            double shopHoursSeconds = (2d + ((18d * 60d + 5d) / 1440d)) * WorldClock.DaySeconds;
            Func<string?> provClosedReason = () => TownOpeningHours.DescribeClosed(TradeCatalog.ProvisionerService, shopHoursSeconds);
            Refusal? closedOpenRefusal = screen.OpenShop(liveSite, TradeCatalog.ProvisionerService, () => true, provClosedReason);
            Check(closedOpenRefusal is not null && closedOpenRefusal.Why == "Closed — opens at 07:30.",
                $"12.18 OpenShop refuses attended-but-closed counter at 18:05 (why='{closedOpenRefusal?.Why}', #13422 R13422-1)");

            // Open at 17:59 while open & attended, then cross 18:00 while keeper stays attending -> Update closes open side!
            shopHoursSeconds = (2d + ((17d * 60d + 59d) / 1440d)) * WorldClock.DaySeconds;
            Check(screen.OpenShop(liveSite, TradeCatalog.ProvisionerService, () => true, provClosedReason) is null
                && screen.Search.Showing == WanderingPackScreen.ShopCounterThingId,
                "12.19 OpenShop succeeds at 17:59 when open and attended (#13422 R13422-1)");
            shopHoursSeconds = (2d + ((18d * 60d + 5d) / 1440d)) * WorldClock.DaySeconds;
            screen.Update();
            Check(screen.Search.Showing != WanderingPackScreen.ShopCounterThingId
                && screen.LastSaid == "Closed — opens at 07:30.",
                $"12.20 PackScreen.Update closes ongoing shop counter after 18:00 closing transition even while attended (showing='{screen.Search.Showing}', lastSaid='{screen.LastSaid}', #13422 R13422-1)");
            screen.Close();

            liveTown.Dispose();
            townPresence.Dispose();
            townSession.Dispose();
        }

        // =========================================================================
        // 13. #13195: PackPage & HotbarPage one-layer-at-a-time `act: "back"`
        // =========================================================================
        Check(screen.OpenPack() is null && screen.IsOpen, "13.1 OpenPack succeeds before act=back checks (#13195)");
        int backSlot = inventory.Held().First().Slot;
        string backKey = screen.Search.Mine.Places[backSlot]!.Value.Lot.Key;
        screen.HandleInput([PackInput(new { act = "pick", own = true, place = backSlot, key = backKey })]);
        Check(screen.Search.Carried is not null, "13.2 Pack holds picked item before first act=back (#13195)");
        screen.HandleInput([PackInput(new { act = "back" })]);
        Check(screen.IsOpen && screen.Search.Carried is null,
            "13.3 First PackPage act=back puts down carried stack and keeps Pack open (#13195)");
        screen.HandleInput([PackInput(new { act = "back" })]);
        Check(!screen.IsOpen, "13.4 Second PackPage act=back closes Pack (#13195)");

        // HotbarPage act=back: puts down carried hotbar entry first, closes arranging on second press
        Check(screen.OpenPack() is null && screen.IsOpen, "13.5 Reopen Pack for HotbarPage act=back (#13195)");
        screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "arrange-open"));
        Check(screen.IsArrangingHotbar, "13.6 Hotbar arranging opens (#13195)");
        int filledHotbarPlace = Enumerable.Range(1, InventorySlots.HotbarSlots).First(p => screen.Arranging.KeyOf(0, p) is not null);
        string filledHotbarKey = screen.Arranging.KeyOf(0, filledHotbarPlace)!;
        screen.HandleInput([HotbarInput(new { act = "pick", row = 0, place = filledHotbarPlace, key = filledHotbarKey })]);
        Check(screen.Arranging.Carried is not null, "13.7 Hotbar arranging carries picked slot entry (#13195)");
        screen.HandleInput([HotbarInput(new { act = "back" })]);
        Check(screen.IsArrangingHotbar && screen.Arranging.Carried is null,
            "13.8 First HotbarPage act=back puts down carried hotbar entry and keeps arranging open (#13195)");
        screen.HandleInput([HotbarInput(new { act = "back" })]);
        Check(!screen.IsArrangingHotbar && screen.IsOpen,
            "13.9 Second HotbarPage act=back closes hotbar arranging while keeping Pack open (#13195)");
        screen.Close();

        // =========================================================================
        // 14. #13247: Histories-followed named items display by name, stay unstacked on Sort, and survive Sled transfers
        // =========================================================================
        const string NamedDispatch = "Reckoning House sealed dispatch";
        inventory.Grant(ItemCatalog.MapCase.Id, 1);
        Check(holdings.AddFollowedItem(ItemCatalog.MapCase, NamedDispatch, new Cause("entrusted", holdings.Provenance.PlayerActor)),
            "14.1 AddFollowedItem places named dispatch into Pack (#13247)");
        Check(screen.OpenPack() is null && screen.IsOpen, "14.2 Open Pack with followed dispatch (#13247)");
        string namedPackJson = WritePackJson();
        Check(namedPackJson.Contains(NamedDispatch, StringComparison.Ordinal) && namedPackJson.Contains(ItemCatalog.MapCase.Name, StringComparison.Ordinal),
            "14.3 PackPage projects followed dispatch by its own name distinct from ordinary Map Case (#13247)");

        screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "sort"));
        Check(holdings.Held().Count(s => s.Item == ItemCatalog.MapCase) >= 2
            && holdings.Held().Any(s => holdings.FollowedNameOfSlot(s.Slot) == NamedDispatch),
            "14.4 Pack sort keeps followed dispatch unstacked with its exact provenance name (#13247)");

        int namedSlot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == NamedDispatch).Slot;
        Check(screen.OpenSled() is null, "14.5 Open Sled beside Pack (#13247)");
        inventory.TransferSlotToSled(namedSlot, ItemCatalog.MapCase, 1, out int stowedNamed);
        Check(stowedNamed == 1 && holdings.CarriesFollowed(NamedDispatch, includeSled: true) && !holdings.CarriesFollowed(NamedDispatch, includeSled: false),
            "14.6 Stowed followed dispatch rests on Sled with identity preserved (#13247)");
        string sledNamedJson = WritePackJson();
        Check(sledNamedJson.Contains(NamedDispatch, StringComparison.Ordinal),
            "14.7 PackPage projects followed dispatch by its own name on the Sled side (#13247)");

        int targetPackSlot = Enumerable.Range(0, InventorySlots.Count).First(i => !holdings.Held().Any(s => s.Slot == i));
        inventory.TransferFromSledToSlot(ItemCatalog.MapCase, 1, targetPackSlot, out int unstowedNamed, preferredFollowedName: NamedDispatch);
        Check(unstowedNamed == 1 && holdings.FollowedNameOfSlot(targetPackSlot) == NamedDispatch,
            "14.8 Unstowing from Sled restores followed dispatch into Pack with identity intact (#13247)");
        screen.Close();

        // =========================================================================
        // 15. #13247 R13247-2: Explicit unnamed vs named selection on Sled, Chest, and Counter in BOTH directions
        // =========================================================================
        {
            // Cleanly ensure we have exactly 1 named dispatch and 1 ordinary MapCase (both unmarked, Mark.None) in Pack.
            while (holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null))
            {
                int dropOrdinary = holdings.Held().First(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null).Slot;
                inventory.Drop(dropOrdinary, 1, ItemCatalog.MapCase.Id);
            }
            inventory.Grant(ItemCatalog.MapCase.Id, 1);
            Check(holdings.Held().Count(s => s.Item == ItemCatalog.MapCase) == 2
                && holdings.Held().Count(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) == NamedDispatch) == 1
                && holdings.Held().Count(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null) == 1,
                "15.0 Pack holds exactly 1 named dispatch and 1 ordinary MapCase (same ownership mark) for R13247-2 checks");

            int FindOpenLine(string expectedLabel)
            {
                IReadOnlyList<RustyWorlds.Handling.SearchLine?> places = screen.Search.Open.Places;
                for (int i = 0; i < places.Count; i++)
                {
                    if (places[i] is RustyWorlds.Handling.SearchLine line && string.Equals(screen.Call(line), expectedLabel, StringComparison.Ordinal))
                        return i;
                }
                return -1;
            }

            int FindOwnLine(string expectedLabel)
            {
                IReadOnlyList<RustyWorlds.Handling.SearchLine?> places = screen.Search.Mine.Places;
                for (int i = 0; i < places.Count; i++)
                {
                    if (places[i] is RustyWorlds.Handling.SearchLine line && string.Equals(screen.Call(line), expectedLabel, StringComparison.Ordinal))
                        return i;
                }
                return -1;
            }

            void MoveOwnLineToOpen(string label)
            {
                int place = FindOwnLine(label);
                Check(place >= 0, $"Found pack line '{label}' at place {place}");
                string key = screen.Search.Mine.Places[place]!.Value.Lot.Key;
                screen.HandleInput([
                    PackInput(new { act = "pick", own = true, place, key }),
                    PackInput(new { act = "put", own = false, place = -1, key = (string?)null, carries = key, dragged = true }),
                ]);
            }

            void TakeOpenLineToPack(string label, int destSlot = -1)
            {
                int place = FindOpenLine(label);
                Check(place >= 0, $"Found open-side line '{label}' at place {place}");
                string key = screen.Search.Open.Places[place]!.Value.Lot.Key;
                if (destSlot >= 0)
                {
                    screen.HandleInput([
                        PackInput(new { act = "pick", own = false, place, key }),
                        PackInput(new { act = "put", own = true, place = destSlot, key = (string?)null, carries = key, dragged = true }),
                    ]);
                }
                else
                {
                    screen.HandleInput([
                        PackInput(new { act = "choose", own = false, place, key }),
                    ]);
                    string? useErr = screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
                    Check(useErr is null, $"Using open-side line '{label}' succeeded (refusal={useErr ?? "none"})");
                }
            }

            // --- 15A. SLED: Pack -> Sled (dispatch FIRST, ordinary SECOND) and Sled -> Pack per displayed line ---
            Check(screen.OpenSled() is null, "15A.1 Open Sled beside Pack");
            MoveOwnLineToOpen(NamedDispatch);
            Check(!holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && holdings.CarriesFollowed(NamedDispatch, includeSled: true)
                && holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null),
                "15A.2 Moving named line Pack->Sled moved ONLY the dispatch first and left ordinary MapCase in Pack");

            MoveOwnLineToOpen(ItemCatalog.MapCase.Name);
            Check(!holdings.Held().Any(s => s.Item == ItemCatalog.MapCase) && holdings.OnSled(ItemCatalog.MapCase) == 2,
                "15A.3 Moving ordinary line Pack->Sled stowed ordinary MapCase second (both copies now on Sled)");

            // Both displayed lines must appear distinctly on Sled, and choosing the ordinary line MUST NOT take the dispatch!
            Check(FindOpenLine(NamedDispatch) >= 0 && FindOpenLine(ItemCatalog.MapCase.Name) >= 0,
                "15A.4 Sled displays both 'Reckoning House sealed dispatch' and 'Surveyor's Map Case'");
            TakeOpenLineToPack(ItemCatalog.MapCase.Name);
            Check(!holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && holdings.CarriesFollowed(NamedDispatch, includeSled: true)
                && holdings.Held().Count(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null) == 1,
                "15A.5 Choosing ordinary line on Sled (via use) took ONLY ordinary MapCase and left dispatch on Sled");

            // Also verify dragging ordinary line to a specific empty pack slot takes ONLY ordinary (never dispatch).
            MoveOwnLineToOpen(ItemCatalog.MapCase.Name);
            int sledEmptySlot = Enumerable.Range(0, InventorySlots.Count).First(i => !holdings.Held().Any(s => s.Slot == i));
            TakeOpenLineToPack(ItemCatalog.MapCase.Name, sledEmptySlot);
            Check(holdings.Held().Any(s => s.Slot == sledEmptySlot && s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null)
                && !holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && holdings.CarriesFollowed(NamedDispatch, includeSled: true),
                "15A.6 Dragging ordinary line from Sled to specific pack slot moved ONLY ordinary MapCase");

            // Explicit UnnamedOnly refuses when ONLY the dispatch remains on sled; Named(dispatch) takes the dispatch!
            inventory.TransferFromSledToSlot(ItemCatalog.MapCase, 1, -1, out int refusalMoved, followedSelection: FollowedSelection.UnnamedOnly);
            Check(refusalMoved == 0 && holdings.CarriesFollowed(NamedDispatch, includeSled: true),
                "15A.7 Explicit UnnamedOnly refuses when only the dispatch remains on Sled");

            // Now with both copies back on Sled (dispatch first, ordinary second), choose the NAMED line -> moves ONLY dispatch!
            MoveOwnLineToOpen(ItemCatalog.MapCase.Name);
            TakeOpenLineToPack(NamedDispatch);
            Check(holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && !holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null)
                && holdings.OnSled(ItemCatalog.MapCase) == 1,
                "15A.8 Choosing named line on Sled moved ONLY dispatch and left ordinary MapCase on Sled");

            // Explicit Named(dispatch) refuses when ONLY ordinary MapCase remains on Sled.
            inventory.TransferFromSledToSlot(ItemCatalog.MapCase, 1, -1, out int namedRefusalMoved, followedSelection: FollowedSelection.Named(NamedDispatch));
            Check(namedRefusalMoved == 0 && holdings.OnSled(ItemCatalog.MapCase) == 1,
                "15A.9 Explicit Named refuses when only ordinary MapCase remains on Sled");

            // Unrestricted bulk request (TakeAll / FollowedSelection.Any) takes BOTH copies!
            MoveOwnLineToOpen(NamedDispatch);
            Check(holdings.OnSled(ItemCatalog.MapCase) == 2, "15A.10 Both copies back on Sled for bulk TakeAll check");
            inventory.TransferFromSledToSlot(ItemCatalog.MapCase, 2, -1, out int bulkSledMoved, followedSelection: FollowedSelection.Any);
            Check(bulkSledMoved == 2 && holdings.OnSled(ItemCatalog.MapCase) == 0
                && holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null),
                "15A.11 Unrestricted bulk sled transfer (FollowedSelection.Any) takes both ordinary and named copies");
            screen.CloseOpenSide();

            // --- 15B. PLACED CHEST: Pack -> Chest (dispatch FIRST, ordinary SECOND) and Chest -> Pack per displayed line ---
            TerrainVoxelAddress r2ChestCell = new(
                (int)Math.Floor(player.WorldFeetPosition.X) + 1,
                (int)Math.Floor(player.WorldFeetPosition.Y),
                (int)Math.Floor(player.WorldFeetPosition.Z));
            chestEntities.Place(BlockEntityKind.Container, r2ChestCell);
            worldThings.SyncBuiltStructures(null, chestEntities);
            string r2ChestId = WorldThingsModule.PlacedContainerId(r2ChestCell);
            Check(screen.OpenWorldContainer(r2ChestId) is null, $"15B.1 Open placed chest beside Pack (lastSaid={screen.LastSaid})");

            MoveOwnLineToOpen(NamedDispatch);
            Check(!holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null),
                "15B.2 Moving named line Pack->Chest stashed ONLY dispatch first");
            MoveOwnLineToOpen(ItemCatalog.MapCase.Name);
            Check(!holdings.Held().Any(s => s.Item == ItemCatalog.MapCase),
                "15B.3 Moving ordinary line Pack->Chest stashed ordinary MapCase second");

            Check(FindOpenLine(NamedDispatch) >= 0 && FindOpenLine(ItemCatalog.MapCase.Name) >= 0,
                "15B.4 Chest displays both 'Reckoning House sealed dispatch' and 'Surveyor's Map Case'");
            TakeOpenLineToPack(ItemCatalog.MapCase.Name);
            Check(!holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && holdings.Held().Count(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null) == 1
                && worldThings.SnapshotFollowedContainerItems(r2ChestId).Any(f => f.Name == NamedDispatch),
                "15B.5 Choosing ordinary line in Chest (via use) took ONLY ordinary MapCase and left dispatch in Chest");

            // Dragging ordinary line from Chest to a specific empty pack slot also leaves dispatch in Chest!
            MoveOwnLineToOpen(ItemCatalog.MapCase.Name);
            int chestEmptySlot = Enumerable.Range(0, InventorySlots.Count).First(i => !holdings.Held().Any(s => s.Slot == i));
            TakeOpenLineToPack(ItemCatalog.MapCase.Name, chestEmptySlot);
            Check(holdings.Held().Any(s => s.Slot == chestEmptySlot && s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null)
                && !holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && worldThings.SnapshotFollowedContainerItems(r2ChestId).Any(f => f.Name == NamedDispatch),
                "15B.6 Dragging ordinary line from Chest to specific pack slot moved ONLY ordinary MapCase");

            Check(worldThings.TransferFromContainer(r2ChestId, ItemCatalog.MapCase, 1, -1, followedSelection: FollowedSelection.UnnamedOnly).Moved == 0,
                "15B.7 Explicit UnnamedOnly refuses when only dispatch remains in Chest");

            // Choosing named line moves ONLY dispatch and leaves ordinary MapCase in Chest!
            MoveOwnLineToOpen(ItemCatalog.MapCase.Name);
            TakeOpenLineToPack(NamedDispatch);
            Check(holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && !holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null)
                && worldThings.TryGetContainerInfo(r2ChestId, out var r2ChestInfo) && r2ChestInfo.Items.Any(i => i.Item == ItemCatalog.MapCase && i.Count == 1),
                "15B.8 Choosing named line in Chest moved ONLY dispatch and left ordinary MapCase in Chest");

            Check(worldThings.TransferFromContainer(r2ChestId, ItemCatalog.MapCase, 1, -1, followedSelection: FollowedSelection.Named(NamedDispatch)).Moved == 0,
                "15B.9 Explicit Named refuses when only ordinary MapCase remains in Chest");

            // Unrestricted bulk request takes BOTH from Chest!
            MoveOwnLineToOpen(NamedDispatch);
            (int bulkChestMoved, _) = worldThings.TransferFromContainer(r2ChestId, ItemCatalog.MapCase, 2, -1, followedSelection: FollowedSelection.Any);
            Check(bulkChestMoved == 2 && holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null),
                "15B.10 Unrestricted bulk chest transfer (FollowedSelection.Any) takes both ordinary and named copies");
            screen.CloseOpenSide();

            // --- 15C. SHOP COUNTER: Pack -> Counter (dispatch FIRST, ordinary SECOND) and Counter -> Pack per displayed line ---
            trade.SetPurseCoins(crowns: 5UL, silvers: 0UL, coppers: 0UL);
            Check(screen.OpenShop(portSite, TradeCatalog.GoodsService) is null, "15C.1 Open Goods counter beside Pack");

            // Clear any pre-existing ordinary MapCases on the counter so our 2 sold items are the exact copies under test.
            while (trade.Buy(portSite, TradeCatalog.GoodsService, ItemCatalog.MapCase, 1, followedSelection: FollowedSelection.UnnamedOnly).Succeeded)
            {
                int extraOrd = holdings.Held().First(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null).Slot;
                inventory.Drop(extraOrd, 1, ItemCatalog.MapCase.Id);
            }
            if (!holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null))
                inventory.Grant(ItemCatalog.MapCase.Id, 1);
            screen.Update();

            MoveOwnLineToOpen(NamedDispatch);
            Check(!holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && trade.SnapshotFollowedShelfItems(portSite, TradeCatalog.GoodsService).Any(f => f.Name == NamedDispatch)
                && holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null),
                "15C.2 Selling named line Pack->Counter sold ONLY dispatch first");
            MoveOwnLineToOpen(ItemCatalog.MapCase.Name);
            Check(!holdings.Held().Any(s => s.Item == ItemCatalog.MapCase),
                "15C.3 Selling ordinary line Pack->Counter sold ordinary MapCase second");

            Check(FindOpenLine(NamedDispatch) >= 0 && FindOpenLine(ItemCatalog.MapCase.Name) >= 0,
                "15C.4 Shop counter displays both 'Reckoning House sealed dispatch' and 'Surveyor's Map Case'");
            TakeOpenLineToPack(ItemCatalog.MapCase.Name);
            Check(!holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && holdings.Held().Count(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null) == 1
                && trade.SnapshotFollowedShelfItems(portSite, TradeCatalog.GoodsService).Any(f => f.Name == NamedDispatch),
                "15C.5 Buying ordinary line on Counter (via use) bought ONLY ordinary MapCase and left dispatch on Counter");

            // Dragging ordinary line from Counter to a specific pack slot also leaves dispatch on Counter!
            MoveOwnLineToOpen(ItemCatalog.MapCase.Name);
            int shopEmptySlot = Enumerable.Range(0, InventorySlots.Count).First(i => !holdings.Held().Any(s => s.Slot == i));
            TakeOpenLineToPack(ItemCatalog.MapCase.Name, shopEmptySlot);
            Check(holdings.Held().Any(s => s.Slot == shopEmptySlot && s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null)
                && !holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && trade.SnapshotFollowedShelfItems(portSite, TradeCatalog.GoodsService).Any(f => f.Name == NamedDispatch),
                "15C.6 Dragging ordinary line from Counter to specific pack slot bought ONLY ordinary MapCase");

            Check(!trade.Buy(portSite, TradeCatalog.GoodsService, ItemCatalog.MapCase, 1, followedSelection: FollowedSelection.UnnamedOnly).Succeeded,
                "15C.7 Explicit UnnamedOnly Buy refuses when only dispatch remains on Counter");

            // Buying named line moves ONLY dispatch and leaves ordinary MapCase on Counter!
            MoveOwnLineToOpen(ItemCatalog.MapCase.Name);
            TakeOpenLineToPack(NamedDispatch);
            Check(holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && !holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null)
                && !trade.SnapshotFollowedShelfItems(portSite, TradeCatalog.GoodsService).Any(f => f.Name == NamedDispatch),
                "15C.8 Buying named line on Counter bought ONLY dispatch and left ordinary MapCase on Counter");

            Check(!trade.Buy(portSite, TradeCatalog.GoodsService, ItemCatalog.MapCase, 1, followedSelection: FollowedSelection.Named(NamedDispatch)).Succeeded,
                "15C.9 Explicit Named Buy refuses when only ordinary MapCase remains on Counter");

            // Unrestricted bulk Buy (FollowedSelection.Any) buys BOTH copies!
            MoveOwnLineToOpen(NamedDispatch);
            TradeOutcome bulkBuy = trade.Buy(portSite, TradeCatalog.GoodsService, ItemCatalog.MapCase, 2, followedSelection: FollowedSelection.Any);
            Check(bulkBuy.Succeeded && holdings.CarriesFollowed(NamedDispatch, includeSled: false)
                && holdings.Held().Any(s => s.Item == ItemCatalog.MapCase && holdings.FollowedNameOfSlot(s.Slot) is null),
                $"15C.10 Unrestricted bulk Buy (FollowedSelection.Any) buys both ordinary and named copies ({bulkBuy.Message})");
            screen.Close();
        }

        // =========================================================================
        // 16. Live LotRef + UseBridge + PlayTime parity on owned world containers (#13417)
        // =========================================================================
        {
            const string BridgeShopGroup = "town:pack-bridge/provisioner";
            double clockSec = 100d;
            using WanderingNoticingModule bridgeNoticing = new(
                barriers: barriers,
                clockSeconds: () => clockSec,
                isOverworld: () => true,
                isNight: () => false,
                weatherAir: () => default,
                worldToLocal: frame.ToLocal,
                localToWorld: frame.ToWorld,
                frame: frame,
                engine: engine,
                store: store,
                saveIdentity: terrain.SaveIdentity);
            bridgeNoticing.Start();
            trade.BindWorldPlayer(worldThings.PlayerActor);
            trade.RegisterGroupLabel(BridgeShopGroup, "Pack Bridge Stall");
            worldThings.BindWitnessing(bridgeNoticing, () => clockSec);
            worldThings.BindPlayTime(actions.PlayTime);

            Vector3 feet = player.WorldFeetPosition;
            playerFeet = feet;
            Vector3 stallWorld = feet + new Vector3(0f, 0f, -1.2f);
            string stallId = worldThings.SpawnOwnedStall(
                "stall:pack-bridge",
                stallWorld.X, stallWorld.Y, stallWorld.Z,
                BridgeShopGroup,
                [new SavedWorldItem(ItemCatalog.Bandage.Code, 8)],
                saveNow: false);
            worldThings.RefreshGaze(frame.ToLocal(feet) + new Vector3(0f, 1.62f, 0f), -Vector3.UnitZ);

            // 16.1 Unseen timed take via PackScreen: returns Pending (0 moved synchronously), finishes after world ticks!
            int bandages0 = inventory.Count(ItemCatalog.Bandage);
            Check(screen.OpenWorldContainer(stallId) is null, "16.1 Open owned stall in PackScreen");
            if (screen.Search.OnOwn)
                screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
            Check(screen.Search.Open.Places.Count > 0 && screen.TryGetProjectedWorldLotRef(screen.Search.Open.Places[0]!.Value.Lot, out LotRef projRef) && projRef.Thing == stallId,
                "16.2 PackScreen projected live LotRef for owned stall row");
            Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use")) is null,
                "16.3 PackScreen Take submitted Pending without stepping Uses synchronously");
            Check(screen.HasPendingWorldUse && screen.LastWorldUseOutcome is { Status: UseStatus.Pending },
                "16.4 PackScreen surfaces UseStatus.Pending immediately");
            Check(inventory.Count(ItemCatalog.Bandage) == bandages0,
                "16.5 Zero items moved synchronously before world ticks");

            for (int step = 1; step <= 8; step++)
            {
                worldThings.Update(new ProductStep(step, 1u, 0.1d));
                screen.Update();
            }
            Check(!screen.HasPendingWorldUse && screen.LastWorldUseOutcome is { Status: UseStatus.Finished },
                $"16.6 Unseen PackScreen Take settled to UseStatus.Finished after world ticks (outcome={screen.LastWorldUseOutcome})");
            Check(inventory.Count(ItemCatalog.Bandage) > bandages0,
                "16.7 Unseen PackScreen Take transferred bandages into pack on completion");

            // 16.2 Closing PackScreen mid-use continues cleanly to ONE Finished outcome without crashing!
            int bandagesBeforeClose = inventory.Count(ItemCatalog.Bandage);
            string closeStallId = worldThings.SpawnOwnedStall(
                "stall:pack-bridge-close",
                stallWorld.X + 0.5d, stallWorld.Y, stallWorld.Z,
                BridgeShopGroup,
                [new SavedWorldItem(ItemCatalog.Bandage.Code, 6)],
                saveNow: false);
            Check(screen.OpenWorldContainer(closeStallId) is null, "16.8 Opened stall for close-mid-use check");
            if (screen.Search.OnOwn)
                screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
            Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use")) is null && screen.HasPendingWorldUse,
                "16.9 Started second timed Take via PackScreen");
            worldThings.Update(new ProductStep(20, 1u, 0.15d));
            screen.Close();
            Check(!screen.IsOpen, "16.10 Closed PackScreen mid-use");
            for (int step = 21; step <= 28; step++)
                worldThings.Update(new ProductStep(step, 1u, 0.1d));
            Check(!screen.HasPendingWorldUse && screen.LastWorldUseOutcome is { Status: UseStatus.Finished },
                $"16.11 Closing PackScreen mid-use still settled cleanly to UseStatus.Finished (outcome={screen.LastWorldUseOutcome})");
            Check(inventory.Count(ItemCatalog.Bandage) > bandagesBeforeClose,
                "16.12 Closing PackScreen mid-use transferred goods once");

            // 16.3 Explicit cancel mid-use (interrupted) -> single Refused (BrokeOff), 0 moved!
            int bandagesBeforeCancel = inventory.Count(ItemCatalog.Bandage);
            string cancelStallId = worldThings.SpawnOwnedStall(
                "stall:pack-bridge-cancel",
                stallWorld.X - 0.5d, stallWorld.Y, stallWorld.Z,
                BridgeShopGroup,
                [new SavedWorldItem(ItemCatalog.Bandage.Code, 5)],
                saveNow: false);
            Check(screen.OpenWorldContainer(cancelStallId) is null, "16.13 Opened stall for cancel-mid-use check");
            if (screen.Search.OnOwn)
                screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
            Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use")) is null && screen.HasPendingWorldUse,
                "16.14 Started timed Take for explicit cancel check");
            worldThings.Update(new ProductStep(30, 1u, 0.15d));
            Check(screen.CancelPendingWorldUse(), "16.15 CancelPendingWorldUse cancelled active pending transfer");
            Check(!screen.HasPendingWorldUse
                && screen.LastWorldUseOutcome is { Status: UseStatus.Refused, Used: { How: UsedHow.BrokeOff } },
                $"16.16 Cancelled transfer settled to Refused/BrokeOff (outcome={screen.LastWorldUseOutcome})");
            Check(inventory.Count(ItemCatalog.Bandage) == bandagesBeforeCancel,
                "16.17 Cancelled transfer moved zero items");

            // 16.4 Witnessed under DiscoveryPolicy.Prevented -> immediate Pending + callout, then Refused on completion!
            List<string> packWitnessCallouts = [];
            worldThings.OnWitnessCallout += (_, _, _, line) => packWitnessCallouts.Add(line);
            worldThings.DiscoveryPolicy = DiscoveryPolicy.Prevented;
            worldThings.RegisterWitness(
                ActorOrigin.Seeded("town:pack-bridge", "watcher"),
                "person:pack-watcher",
                "Maren Holt",
                BridgeShopGroup,
                feet + new Vector3(0f, 0f, -2.6f),
                facingYawRadians: MathF.PI);
            int bandagesBeforePrevented = inventory.Count(ItemCatalog.Bandage);
            Check(screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use")) is null && screen.HasPendingWorldUse,
                "16.18 Witnessed Take started Pending via PackScreen");
            Check(packWitnessCallouts.Any(c => c.Contains("Maren Holt", StringComparison.Ordinal)),
                "16.19 Witness emitted immediate callout on UsedHow.Began");
            for (int step = 31; step <= 40; step++)
            {
                worldThings.Update(new ProductStep(step, 1u, 0.1d));
                screen.Update();
            }
            Check(!screen.HasPendingWorldUse
                && screen.LastWorldUseOutcome is { Status: UseStatus.Refused }
                && screen.LastSaid.Contains("stops your hand", StringComparison.Ordinal),
                $"16.20 Witnessed Take settled Refused under DiscoveryPolicy.Prevented (outcome={screen.LastWorldUseOutcome}, lastSaid='{screen.LastSaid}')");
            Check(inventory.Count(ItemCatalog.Bandage) == bandagesBeforePrevented,
                "16.21 Prevented Take moved zero items");

            // 16.5 PlayTime.HeldFast refuses upfront with RefusalKind.QuestionWaiting, 0 moved!
            bool hardHeld = true;
            actions.PlayTime.Holds("pack-test-hold", () => hardHeld, alsoByHand: true);
            string? heldWhy = screen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
            Check(heldWhy is not null
                && screen.LastWorldUseOutcome is { Status: UseStatus.Refused, Refusal: { Kind: RefusalKind.QuestionWaiting } },
                $"16.22 PlayTime.HeldFast refused PackScreen Take upfront (why='{heldWhy}', outcome={screen.LastWorldUseOutcome})");
            hardHeld = false;

            // 16.6 Stale LotRef (container entity Made mismatch) refuses upfront with RefusalKind.Changed!
            LotRef staleLotRef = default;
            Check(screen.Search.Open.Places.Count > 0 && screen.TryGetProjectedWorldLotRef(screen.Search.Open.Places[0]!.Value.Lot, out staleLotRef),
                "16.23 Captured projected LotRef for cancelStallId");
            LotRef mismatchedMade = staleLotRef with { Made = new Rusty.Engine.Entities.EntityId(staleLotRef.Made.Value + 9999UL) };
            UseOutcome staleOutcome = worldThings.SubmitLotRef(in mismatchedMade, worldThings.TakeVerbName, many: 1UL);
            Check(staleOutcome.Status == UseStatus.Refused && staleOutcome.Refusal is { Kind: RefusalKind.Changed },
                $"16.24 Stale projected LotRef (Made mismatch) refused upfront (outcome={staleOutcome})");
            screen.Close();
        }
    }
    finally
    {
        screen.Dispose();
        trade.Dispose();
        actions.Dispose();
        worldThings.Dispose();
        inventory.Dispose();
        player.Dispose();
        terrain.Dispose();
        sky.Dispose();
        ui.Dispose();
        store.Dispose();
        inputState.Dispose();
    }
});
}
finally
{
    try { Directory.Delete(tempRoot, recursive: true); } catch { }
}

Console.WriteLine($"PackScreen checks: {checks - failures}/{checks} passed");
return failures == 0 ? 0 : 1;
