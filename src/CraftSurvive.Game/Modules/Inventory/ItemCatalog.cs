using Rusty.Engine.Mechanics;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>A count of one kind of item.</summary>
internal readonly record struct ItemCount(CatalogItem Item, int Count);

/// <summary>What an item is for, when the player uses it.</summary>
internal enum ItemUse
{
    /// <summary>Material: crafted from, never used directly.</summary>
    None,

    /// <summary>Eaten: its value is nourishment.</summary>
    Food,

    /// <summary>Applied: its value is health given back.</summary>
    Healing,

    /// <summary>Spent when a light is placed.</summary>
    Light,

    /// <summary>Worn or wielded in an equipment slot (#11804).</summary>
    Equipment,
}

/// <summary>Wearable and wielded equipment slots on the traveller (#11804).</summary>
internal enum EquipmentSlot
{
    Head = 0,
    Body = 1,
    Hands = 2,
    Feet = 3,
    MainHand = 4,
    OffHand = 5,
}

/// <summary>Canonical ordering, wire identifiers, and display labels for <see cref="EquipmentSlot"/> (#11804).</summary>
internal static class EquipmentSlots
{
    internal const int Count = 6;

    internal static IReadOnlyList<EquipmentSlot> All { get; } =
    [
        EquipmentSlot.Head,
        EquipmentSlot.Body,
        EquipmentSlot.Hands,
        EquipmentSlot.Feet,
        EquipmentSlot.MainHand,
        EquipmentSlot.OffHand,
    ];

    internal static bool IsValid(EquipmentSlot slot) => (int)slot is >= 0 and < Count;

    internal static string Id(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.Head => "head",
        EquipmentSlot.Body => "body",
        EquipmentSlot.Hands => "hands",
        EquipmentSlot.Feet => "feet",
        EquipmentSlot.MainHand => "main-hand",
        EquipmentSlot.OffHand => "off-hand",
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "Unknown equipment slot."),
    };

    internal static string Label(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.Head => "Head",
        EquipmentSlot.Body => "Body",
        EquipmentSlot.Hands => "Hands",
        EquipmentSlot.Feet => "Feet",
        EquipmentSlot.MainHand => "Main hand",
        EquipmentSlot.OffHand => "Off hand",
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "Unknown equipment slot."),
    };

    internal static bool TryParse(string? id, out EquipmentSlot slot)
    {
        switch ((id ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "head": slot = EquipmentSlot.Head; return true;
            case "body": slot = EquipmentSlot.Body; return true;
            case "hands": slot = EquipmentSlot.Hands; return true;
            case "feet": slot = EquipmentSlot.Feet; return true;
            case "main-hand":
            case "mainhand":
            case "main hand": slot = EquipmentSlot.MainHand; return true;
            case "off-hand":
            case "offhand":
            case "off hand": slot = EquipmentSlot.OffHand; return true;
            default: slot = default; return false;
        }
    }
}

/// <summary>Gameplay properties of a wearable or wielded item (#11804).</summary>
internal sealed record GearProfile(
    EquipmentSlot Slot,
    int Armour = 0,
    int GuardBonus = 0,
    double Warmth = 0d,
    double Waterproof = 0d,
    string WeaponId = "",
    string Summary = "");

/// <summary>Aggregate combat and weather bonuses granted by all currently worn gear (#11804).</summary>
internal readonly record struct EquipmentTotals(
    int Armour,
    int GuardBonus,
    double Warmth,
    double Waterproof,
    string MainHandWeaponId)
{
    /// <summary>Weather gear mitigates up to 75% of chill and wetting so storms still press the traveller.</summary>
    internal const double MaximumWeatherProtection = 0.75d;

    internal static EquipmentTotals Empty => new(0, 0, 0d, 0d, string.Empty);

    internal static EquipmentTotals From(IEnumerable<CatalogItem> worn)
    {
        int armour = 0;
        int guard = 0;
        double warmth = 0d;
        double waterproof = 0d;
        string weaponId = string.Empty;
        foreach (CatalogItem item in worn)
        {
            if (item.Gear is not GearProfile gear) continue;
            armour += gear.Armour;
            guard += gear.GuardBonus;
            warmth += gear.Warmth;
            waterproof += gear.Waterproof;
            if (gear.Slot == EquipmentSlot.MainHand && gear.WeaponId.Length > 0)
            {
                weaponId = gear.WeaponId;
            }
        }

        return new EquipmentTotals(
            armour,
            guard,
            Math.Clamp(warmth, 0d, MaximumWeatherProtection),
            Math.Clamp(waterproof, 0d, MaximumWeatherProtection),
            weaponId);
    }
}

/// <summary>One kind of item the player can carry. The code is its stored identity: append only.</summary>
internal sealed record CatalogItem(
    int Code,
    string Id,
    string Name,
    ItemUse Use,
    double Value,
    GearProfile? Gear = null,
    ulong MaxStack = ItemCatalog.StackMaximum,
    ulong CarryCost = 1UL)
{
    internal bool IsWearable => Gear is not null;

    internal ItemDefinitionId DefinitionId { get; } = ItemDefinitionId.Parse($"craftsurvive.{Id}");

    internal ItemDefinition Definition => new(
        DefinitionId,
        ItemKind.Fungible,
        MaxStack,
        [],
        [new ItemCapacityCost(ItemCatalog.Carry, CarryCost), new ItemCapacityCost(ItemCatalog.SledSpace, 1UL)],
        null,
        []);
}

/// <summary>
/// The items of an expedition. Supplies come from creatures (meat, hide, claws) and from the caches
/// at places reached for the first time (cloth, oil, rations); crafting turns them into food that
/// keeps, bandages, torches, and frontier wearable gear (#11804).
/// </summary>
internal static class ItemCatalog
{
    /// <summary>How many of one fungible kind a stack may hold.</summary>
    internal const ulong StackMaximum = 99UL;

    /// <summary>Wearable gear items occupy one slot apiece.</summary>
    internal const ulong EquipmentStackMaximum = 1UL;

    /// <summary>The carry metric items cost against, and how much the player can carry.</summary>
    internal static CapacityMetricId Carry { get; } = CapacityMetricId.Parse("craftsurvive.carry");

    internal const ulong CarryLimit = 120UL;

    /// <summary>What an item takes up on the sled, one each whatever it weighs, and how many the sled holds.</summary>
    internal static CapacityMetricId SledSpace { get; } = CapacityMetricId.Parse("craftsurvive.sled");

    internal const int SledLimit = 400;

    internal static CatalogItem Meat { get; } = new(1, "meat", "Meat", ItemUse.Food, 12d);

    internal static CatalogItem Hide { get; } = new(2, "hide", "Hide", ItemUse.None, 0d);

    internal static CatalogItem Claw { get; } = new(3, "claw", "Claw", ItemUse.None, 0d);

    internal static CatalogItem Cloth { get; } = new(4, "cloth", "Cloth", ItemUse.None, 0d);

    internal static CatalogItem Oil { get; } = new(5, "oil", "Oil", ItemUse.None, 0d);

    internal static CatalogItem Ration { get; } = new(6, "ration", "Ration", ItemUse.Food, 40d);

    internal static CatalogItem Bandage { get; } = new(7, "bandage", "Bandage", ItemUse.Healing, 8d);

    internal static CatalogItem Torch { get; } = new(8, "torch", "Torch", ItemUse.Light, 0d);

    // --- Frontier wearable gear & melee weapons (append-only codes 9..17, #11804) ---

    internal static CatalogItem Hat { get; } = new(
        9, "hat", "Waxed Field Hat", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.Head, Armour: 2, Warmth: 0.12d, Waterproof: 0.20d,
            Summary: "Broad-brimmed waxed felt hat that sheds rain and cuts wind chill."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem Coat { get; } = new(
        10, "coat", "Oilskin Greatcoat", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.Body, Armour: 6, Warmth: 0.25d, Waterproof: 0.30d,
            Summary: "Heavy treated canvas coat built for long storms and brush."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Gloves { get; } = new(
        11, "gloves", "Hide Gloves", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.Hands, Armour: 2, Warmth: 0.15d, Waterproof: 0.08d,
            Summary: "Supple tanned gauntlets protecting fingers against frost and thorns."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem Boots { get; } = new(
        12, "boots", "Hobnail Trail Boots", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.Feet, Armour: 3, Warmth: 0.15d, Waterproof: 0.15d,
            Summary: "Sturdy greased leather boots braced for wet ground and stone."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Blade { get; } = new(
        13, "blade", "Frontier Blade", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "blade",
            Summary: "Balanced cutting steel; dependable reach and quick recovery."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Hatchet { get; } = new(
        14, "hatchet", "Camp Hatchet", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "hatchet",
            Summary: "Heavy frontier axe with strong chopping power and knockback."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Spear { get; } = new(
        15, "spear", "Boar Spear", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "spear",
            Summary: "Long-hafted piercing spear that keeps beasts at arm's length."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Lantern { get; } = new(
        16, "lantern", "Brass Storm Lantern", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand, Armour: 1, GuardBonus: 2, Warmth: 0.08d, Waterproof: 0.05d,
            Summary: "Shuttered brass lantern warming the hand on dark watches."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem Buckler { get; } = new(
        17, "buckler", "Ironbound Buckler", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand, Armour: 5, GuardBonus: 6,
            Summary: "Compact iron-rimmed cedar targe for turning claws and fangs."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Pickaxe { get; } = new(
        18, "pickaxe", "Miner's Pickaxe", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "pickaxe",
            Summary: "Forged double-ended delving pickaxe with rock spike and chisel edge."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem Cutlass { get; } = new(
        19, "cutlass", "Naval Cutlass", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "cutlass",
            Summary: "Short heavy Pattern 1841 boarding cutlass with blackened iron basket guard."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Spadroon { get; } = new(
        20, "spadroon", "Officer's Spadroon", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "spadroon",
            Summary: "Slender straight gilt-hilted officer's blade built for quick thrusts."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Bowie { get; } = new(
        21, "bowie", "Bowie Knife", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "bowie",
            Summary: "Broad clip-point frontier belt knife with brass guard and riveted walnut grip."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem Dirk { get; } = new(
        22, "dirk", "Sailor's Dirk", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "dirk",
            Summary: "Compact double-edged maritime dirk with cuffed leather grip and brass quillons."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem FellingAxe { get; } = new(
        23, "felling_axe", "Felling Axe", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "felling_axe",
            Summary: "Long S-hafted frontier timber axe with heavy forged iron head."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem Billhook { get; } = new(
        24, "billhook", "Woodsman's Billhook", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "billhook",
            Summary: "Curved socketed brush-clearing billhook with honed inner beak."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem RockPick { get; } = new(
        25, "rock_pick", "Geologist's Rock-Pick", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "rock_pick",
            Summary: "Strapped naturalist's masonry hammer and tapered rock-splitting pick."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem BlacksmithHammer { get; } = new(
        26, "blacksmith_hammer", "Blacksmith's Hammer", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "blacksmith_hammer",
            Summary: "Heavy cross-peen forging hammer with octagonal striking face and ash haft."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Handsaw { get; } = new(
        27, "handsaw", "Carpenter's Hand-Saw", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "handsaw",
            Summary: "Tempered crosscut saw with carved walnut grip and brass split-nut medallions."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Alpenstock { get; } = new(
        28, "alpenstock", "Iron-Shod Alpenstock", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "alpenstock",
            Summary: "Mountain ash expedition staff fitted with forged alpine spike and trail hook."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem PitchTorch { get; } = new(
        29, "pitch_torch", "Iron-Caged Pitch Torch", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand, Warmth: 0.14d,
            Summary: "Tarred oakum expedition torch in a wrought-iron fire basket with drip cup."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem Crowbar { get; } = new(
        30, "crowbar", "Iron Crowbar", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "crowbar",
            Summary: "Hand-forged octagonal iron pry bar with split gooseneck claw and leather grip."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem Mattock { get; } = new(
        31, "mattock", "Grubbing Mattock", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "mattock",
            Summary: "Frontier pick-adze with broad horizontal digging blade and vertical root cutter."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem Spyglass { get; } = new(
        32, "spyglass", "Brass Spyglass", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "Three-draw brass and stitched-leather marine spyglass for scouting distant terrain."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem Compass { get; } = new(
        33, "compass", "Surveyor's Pocket Compass", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "Hinged brass surveyor's compass with inked parchment rose and sighting mirror."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem Spade { get; } = new(
        34, "spade", "Trench Spade", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "spade",
            Summary: "Strapped frontier digging spade with forged iron foot treads and ash D-grip."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem WoodMaul { get; } = new(
        35, "wood_maul", "Iron-Banded Maul", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "wood_maul",
            Summary: "Heavy hardwood splitting beetle bound with four shrink-fit forged iron hoops."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem HarbourGaff { get; } = new(
        36, "harbour_gaff", "Harbour Boat-Hook", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "harbour_gaff",
            Summary: "Long ash maritime gaff fitted with wrought-iron pushing pike and curved mooring hook."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem OilFlask { get; } = new(
        37, "oil_flask", "Copper Oil Flask", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "Hammered copper and brass expedition lamp-oil flask with stitched leather belly band."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem FlintlockPistol { get; } = new(
        38, "flintlock_pistol", "Dragoon Flintlock Pistol", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "flintlock_pistol",
            Summary: "1810s brass-mounted sea-service flintlock pistol with working cock, frizzen, and under-barrel ramrod."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem PercussionRifle { get; } = new(
        39, "percussion_rifle", "Plains Percussion Rifle", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "percussion_rifle",
            Summary: "1845s Hawken-style octagonal-barrel caplock rifle with brass patchbox and sliding hickory ramrod."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem PercussionPistol { get; } = new(
        40, "percussion_pistol", "Percussion Belt Pistol", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "percussion_pistol",
            Summary: "1840s checkered-walnut octagonal-barrel caplock belt pistol with dolphin hammer and steel ramrod."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem FlintlockMusket { get; } = new(
        41, "flintlock_musket", "Frontier Flintlock Musket", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "flintlock_musket",
            Summary: "1815s full-stocked three-band trade flintlock musket with sling swivel and trumpet-head ramrod."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem DoubleBarrelFowler { get; } = new(
        42, "double_barrel_fowler", "Double-Barrel Fowler", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "double_barrel_fowler",
            Summary: "1845s side-by-side twin-hammer percussion fowling piece with dual triggers and under-rib ramrod."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem PercussionRevolver { get; } = new(
        43, "percussion_revolver", "Navy Percussion Revolver", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "percussion_revolver",
            Summary: "1851 six-chamber cap-and-ball percussion revolver with rotating engraved cylinder and hinged loading lever."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem SocketBayonet { get; } = new(
        44, "socket_bayonet", "Triangular Socket Bayonet", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1815s-1850s fluted three-sided steel socket bayonet with offset elbow that locks onto round military musket barrels."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem SwordBayonet { get; } = new(
        45, "sword_bayonet", "Yataghan Sword Bayonet", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "sword_bayonet",
            Summary: "1850s brass-hilted yataghan sword bayonet usable standalone in hand or fixed onto a military rifle's side lug bar."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem RifledMusket { get; } = new(
        46, "rifled_musket", "1853 Rifled Musket", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "rifled_musket",
            Summary: "1853 Pattern percussion rifled musket with Armory-bright barrel, 3 iron bands, folding ladder sight, and socket bayonet lug."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem MilitaryRifle { get; } = new(
        47, "military_rifle", "Rifleman's Percussion Rifle", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "military_rifle",
            Summary: "1841/1855 military percussion rifle with twin brass bands, patchbox, and right-side steel lug bar for a yataghan sword bayonet."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem BrassBlunderbuss { get; } = new(
        48, "brass_blunderbuss", "Naval Brass Blunderbuss", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "brass_blunderbuss",
            Summary: "1820s flared bell-mouthed cast-brass flintlock blunderbuss fitted with an under-barrel folding spring bayonet."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem CavalryCarbine { get; } = new(
        49, "cavalry_carbine", "Percussion Cavalry Carbine", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "cavalry_carbine",
            Summary: "1840s short percussion cavalry carbine with steel saddle ring and bar plus a captive hinged swivel ramrod."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem KentuckyRifle { get; } = new(
        50, "kentucky_rifle", "Kentucky Long Rifle", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "kentucky_rifle",
            Summary: "1815s full-stocked curly tiger-maple Pennsylvania flintlock long rifle with ornate brass patchbox and slender octagonal barrel."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem DragoonRevolver { get; } = new(
        51, "dragoon_revolver", "1848 Dragoon Revolver", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "dragoon_revolver",
            Summary: "1848 heavy-framed .44 cap-and-ball horse pistol with square-back brass guard, loading lever, and detachable shoulder-stock mount."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem DragoonShoulderStock { get; } = new(
        52, "dragoon_shoulder_stock", "Dragoon Shoulder Stock", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "Walnut and tarnished-brass clamping cavalry shoulder stock built to lock onto an 1848 Dragoon revolver."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem PepperboxRevolver { get; } = new(
        53, "pepperbox_revolver", "6-Barrel Pepperbox", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "pepperbox_revolver",
            Summary: "1845s scroll-engraved boxlock percussion pepperbox with flat top bar-hammer and rotating six-barrel fluted steel cluster."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem PocketDerringer { get; } = new(
        54, "pocket_derringer", "Philadelphia Derringer", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "pocket_derringer",
            Summary: "1850s palm-sized big-bore percussion pocket pistol with checkered bird's-head walnut grip and German-silver inlays."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem CoachGun { get; } = new(
        55, "coach_gun", "Percussion Coach Gun", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "coach_gun",
            Summary: "1850s short twin-barrel 12-gauge stagecoach percussion scattergun with engraved back-action locks and twin dolphin hammers."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem BreechCarbine { get; } = new(
        56, "breech_carbine", "Falling-Block Breech Carbine", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "breech_carbine",
            Summary: "1850s Sharps-style falling-block percussion cavalry carbine with under-lever sliding breech, folding ladder sight, and brass saddle ring."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem DuelingPistol { get; } = new(
        57, "dueling_pistol", "Saw-Handle Dueling Pistol", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "dueling_pistol",
            Summary: "1820s Manton-style gentleman's flintlock target pistol with slender octagonal browned barrel, saw-handle walnut grip, and silver furniture."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem RevolvingRifle { get; } = new(
        58, "revolving_rifle", "Sidehammer Revolving Rifle", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.MainHand, WeaponId: "revolving_rifle",
            Summary: "1855s five-shot fluted revolving percussion rifle with solid tarnished-brass frame, scrolled finger-spur guard, and creeping loading lever."),
        MaxStack: EquipmentStackMaximum, CarryCost: 3UL);

    internal static CatalogItem PowderHorn { get; } = new(
        59, "powder_horn", "Carved Powder Horn", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "Sweeping frontier cow-horn powder horn with walnut base plug, brass dome tacks, carved banded spout, and wooden stopper."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem PowderFlask { get; } = new(
        60, "powder_flask", "Copper Powder Flask", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s embossed scallop-fluted hammered copper percussion powder flask with spring-lever brass measuring charger spout."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem CapPouch { get; } = new(
        61, "cap_pouch", "Leather Cap Pouch", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1850s saddle-stitched chestnut bridle-leather percussion cap pouch with sheepskin throat fleece and brass finial stud."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem BulletMold { get; } = new(
        62, "bullet_mold", "Iron Bullet Mold", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s forged-iron scissor round-ball bullet mold with pivoted blued-steel sprue cutter, brass hinge screw, and walnut handles."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem CartridgeBox { get; } = new(
        63, "cartridge_box", "Leather Cartridge Box", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1850s blackened bridle-leather paper-cartridge box with overhanging front flap and domed oval tarnished-brass medallion plate."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem TinCanteen { get; } = new(
        64, "tin_canteen", "Wool-Covered Tin Canteen", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s flattened pewter-tin drum canteen stitched in coarse olive-drab wool felt with a chained cork stopper and iron sling loops."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem Tinderbox { get; } = new(
        65, "tinderbox", "Brass Pocket Tinderbox", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1830s hammered antique-brass oval pocket tinderbox holding charcloth, a scrolled forged-iron firesteel striker, and chipped flint."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem PocketWatch { get; } = new(
        66, "pocket_watch", "Hunter Pocket Watch", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s engraved antique-brass open-lid hunter pocket watch with cream porcelain dial, blued-steel spade hands, and fluted onion crown."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem MapCase { get; } = new(
        67, "map_case", "Surveyor's Map Case", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s cylindrical waxed saddle-leather dispatch and map tube with stitched end caps, brass roller buckle cinch strap, and sling D-rings."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem FishingCreel { get; } = new(
        68, "fishing_creel", "Wicker Fishing Creel", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s curved D-shaped woven willow wicker angler's creel with slotted lid, dark leather rim binding, and tarnished-brass buckle clasp."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem ApothecaryBottle { get; } = new(
        69, "apothecary_bottle", "Apothecary Tincture Bottle", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s octagonal dark amber-glass apothecary bottle with blank weathered parchment wrap, hemp neck twine, and crimson wax-sealed cork."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem MedicalRoll { get; } = new(
        70, "medical_roll", "Field Surgeon's Roll", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s saddle-stitched leather apothecary and medical roll holding folded linen bandage, corked glass vials, and a steel surgeon's lancet."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem TinCoffeePot { get; } = new(
        71, "tin_coffee_pot", "Tin Camp Coffee Pot", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s soot-patinated hammered pewter-tin campfire coffee pot with S-curved gooseneck spout, domed lid with brass finial, and loop handle."),
        MaxStack: EquipmentStackMaximum, CarryCost: 2UL);

    internal static CatalogItem RationPack { get; } = new(
        72, "ration_pack", "Waxed-Canvas Ration Parcel", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s folded oilcloth trail provisions bundle bound tightly with crisscross hemp butcher's twine and a turned walnut carrying toggle."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    internal static CatalogItem StraightRazor { get; } = new(
        73, "straight_razor", "Sheffield Straight Razor", ItemUse.Equipment, 0d,
        new GearProfile(EquipmentSlot.OffHand,
            Summary: "1840s hollow-ground Sheffield steel folding straight razor with curved monkey-tail tang, mottled amber-horn scales, and brass rivets."),
        MaxStack: EquipmentStackMaximum, CarryCost: 1UL);

    /// <summary>Every item, in code order.</summary>
    internal static IReadOnlyList<CatalogItem> All { get; } =
    [
        Meat, Hide, Claw, Cloth, Oil, Ration, Bandage, Torch,
        Hat, Coat, Gloves, Boots, Blade, Hatchet, Spear, Lantern, Buckler, Pickaxe,
        Cutlass, Spadroon, Bowie, Dirk, FellingAxe, Billhook, RockPick,
        BlacksmithHammer, Handsaw, Alpenstock, PitchTorch,
        Crowbar, Mattock, Spyglass, Compass,
        Spade, WoodMaul, HarbourGaff, OilFlask,
        FlintlockPistol, PercussionRifle,
        PercussionPistol, FlintlockMusket, DoubleBarrelFowler, PercussionRevolver,
        SocketBayonet, SwordBayonet, RifledMusket, MilitaryRifle, BrassBlunderbuss, CavalryCarbine,
        KentuckyRifle, DragoonRevolver, DragoonShoulderStock, PepperboxRevolver, PocketDerringer,
        CoachGun, BreechCarbine, DuelingPistol, RevolvingRifle,
        PowderHorn, PowderFlask, CapPouch, BulletMold, CartridgeBox,
        TinCanteen, Tinderbox, PocketWatch, MapCase, FishingCreel,
        ApothecaryBottle, MedicalRoll, TinCoffeePot, RationPack, StraightRazor,
    ];

    private static readonly Dictionary<ItemDefinitionId, CatalogItem> ByDefinition = All.ToDictionary(item => item.DefinitionId);

    private static readonly Dictionary<ItemDefinitionId, CatalogItem> ByUniqueDefinition = All.ToDictionary(
        item => ItemDefinitionId.Parse($"craftsurvive.unique.{item.Id}"),
        item => item);

    private static readonly Dictionary<int, ItemDefinition> UniqueDefinitionsByCode = All.ToDictionary(
        item => item.Code,
        item => new ItemDefinition(
            ItemDefinitionId.Parse($"craftsurvive.unique.{item.Id}"),
            ItemKind.Unique,
            1UL,
            [],
            [new ItemCapacityCost(Carry, item.CarryCost), new ItemCapacityCost(SledSpace, 1UL)],
            null,
            []));

    /// <summary>Unique-item Engine definition mirroring <paramref name="item"/> for <see cref="RustyWorlds.Containers.ContainerEdit.Becomes"/> (#13247).</summary>
    internal static ItemDefinition UniqueDefinitionOf(CatalogItem item) => UniqueDefinitionsByCode[item.Code];

    /// <summary>Resolves a unique-item Engine definition back to its catalog item, if it is one (#13247).</summary>
    internal static bool TryOfUnique(ItemDefinitionId definition, out CatalogItem item) =>
        ByUniqueDefinition.TryGetValue(definition, out item!);

    /// <summary>The item an Engine stack or unique item is of.</summary>
    internal static CatalogItem Of(ItemDefinitionId definition) =>
        ByDefinition.TryGetValue(definition, out CatalogItem? fungible)
            ? fungible
            : ByUniqueDefinition[definition];

    internal static bool TryFind(string id, out CatalogItem item)
    {
        item = All.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal))!;
        return item is not null;
    }

    internal static bool TryFind(int code, out CatalogItem item)
    {
        item = All.FirstOrDefault(candidate => candidate.Code == code)!;
        return item is not null;
    }
}
