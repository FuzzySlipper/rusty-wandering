using CraftSurvive.Game.Modules.Rpg;
using RustyWorlds.Actors;
using RustyWorlds.Holding;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Phase of an active melee weapon swing.</summary>
internal enum MeleeSwingPhase
{
    Idle = 0,
    Windup = 1,
    Active = 2,
    Recovery = 3,
}

/// <summary>Period-authentic bayonet mounting architecture on a 19th-century firearm.</summary>
internal enum BayonetMountKind
{
    None = 0,
    /// <summary>Round military musket barrel with muzzle lug accepting a fluted triangular socket bayonet.</summary>
    Socket = 1,
    /// <summary>Heavy military rifle barrel with brazed right-side lug bar accepting a brass-hilted sword bayonet.</summary>
    SwordBar = 2,
    /// <summary>Naval/coach blunderbuss with an animated folding under-barrel spring bayonet.</summary>
    IntegratedSpring = 3,
}

/// <summary>Authored definition of one first-person melee weapon or stance in Wandering Years.</summary>
internal sealed record WeaponDefinition(
    string Id,
    string Name,
    DamageType DamageType,
    int Power,
    int AccuracyBonus,
    float ReachMetres,
    float ArcHalfAngleDegrees,
    float WindupSeconds,
    float ActiveSeconds,
    float RecoverySeconds,
    float KnockbackMetres,
    int MaxTargetsPerSwing,
    bool HasMesh)
{
    internal float TotalSwingSeconds => WindupSeconds + ActiveSeconds + RecoverySeconds;

    internal float MinAimDot => MathF.Cos(ArcHalfAngleDegrees * (MathF.PI / 180f));

    internal AttackProfile AttackFor(CharacterAttributes attributes, AttackProfile unarmed) =>
        Id == WeaponCatalog.FistsId
            ? unarmed
            : new AttackProfile(
                Accuracy: unarmed.Accuracy + AccuracyBonus,
                Power: unarmed.Power + Power,
                Type: DamageType);
}

/// <summary>Starter frontier melee weapon roster for combat testing and delving.</summary>
internal static class WeaponCatalog
{
    internal const string BladeId = "blade";
    internal const string CutlassId = "cutlass";
    internal const string SpadroonId = "spadroon";
    internal const string SwordBayonetId = "sword_bayonet";
    internal const string BowieId = "bowie";
    internal const string DirkId = "dirk";
    internal const string HatchetId = "hatchet";
    internal const string FellingAxeId = "felling_axe";
    internal const string BillhookId = "billhook";
    internal const string PickaxeId = "pickaxe";
    internal const string RockPickId = "rock_pick";
    internal const string BlacksmithHammerId = "blacksmith_hammer";
    internal const string HandsawId = "handsaw";
    internal const string AlpenstockId = "alpenstock";
    internal const string CrowbarId = "crowbar";
    internal const string MattockId = "mattock";
    internal const string SpadeId = "spade";
    internal const string WoodMaulId = "wood_maul";
    internal const string HarbourGaffId = "harbour_gaff";
    internal const string FlintlockPistolId = "flintlock_pistol";
    internal const string PercussionPistolId = "percussion_pistol";
    internal const string PercussionRifleId = "percussion_rifle";
    internal const string FlintlockMusketId = "flintlock_musket";
    internal const string RifledMusketId = "rifled_musket";
    internal const string MilitaryRifleId = "military_rifle";
    internal const string BrassBlunderbussId = "brass_blunderbuss";
    internal const string CavalryCarbineId = "cavalry_carbine";
    internal const string DoubleBarrelFowlerId = "double_barrel_fowler";
    internal const string KentuckyRifleId = "kentucky_rifle";
    internal const string PercussionRevolverId = "percussion_revolver";
    internal const string DragoonRevolverId = "dragoon_revolver";
    internal const string PepperboxRevolverId = "pepperbox_revolver";
    internal const string PocketDerringerId = "pocket_derringer";
    internal const string CoachGunId = "coach_gun";
    internal const string BreechCarbineId = "breech_carbine";
    internal const string DuelingPistolId = "dueling_pistol";
    internal const string RevolvingRifleId = "revolving_rifle";
    internal const string SpearId = "spear";
    internal const string FistsId = "fists";

    internal static bool IsFirearm(string? id) =>
        string.Equals(id, FlintlockPistolId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, PercussionPistolId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, PercussionRifleId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, KentuckyRifleId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, FlintlockMusketId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, RifledMusketId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, MilitaryRifleId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, BrassBlunderbussId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, CavalryCarbineId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, DoubleBarrelFowlerId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, PercussionRevolverId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, DragoonRevolverId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, PepperboxRevolverId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, PocketDerringerId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, CoachGunId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, BreechCarbineId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, DuelingPistolId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, RevolvingRifleId, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for shouldered two-handed longarms (rifles, muskets, carbines, shotguns, blunderbuss, revolving rifle).</summary>
    internal static bool IsLongarm(string? id) =>
        string.Equals(id, PercussionRifleId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, KentuckyRifleId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, FlintlockMusketId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, RifledMusketId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, MilitaryRifleId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, BrassBlunderbussId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, CavalryCarbineId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, DoubleBarrelFowlerId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, CoachGunId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, BreechCarbineId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, RevolvingRifleId, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for two-handed melee polearms and heavy long-hafted tools that occupy both hands while carried (#13194).</summary>
    internal static bool IsTwoHandedCarry(string? id) =>
        string.Equals(id, SpearId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, AlpenstockId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, HarbourGaffId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, FellingAxeId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, PickaxeId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, MattockId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, SpadeId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, WoodMaulId, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="id"/> uses the left hand as a support hand while carried in the right hand (#13194).</summary>
    internal static bool UsesSupportHand(string? id, bool stockAttached = false) =>
        IsLongarm(id) || (SupportsDetachableStock(id) && stockAttached);

    /// <summary>Normalizes a Wandering weapon id into the canonical <see cref="HeldHands"/> right-hand item id (<c>null</c> for unarmed/fists).</summary>
    internal static string? ToHeldRightId(string? weaponId)
    {
        if (string.IsNullOrWhiteSpace(weaponId) || string.Equals(weaponId, FistsId, StringComparison.OrdinalIgnoreCase))
            return null;
        return Find(weaponId)?.Id ?? weaponId.Trim().ToLowerInvariant();
    }

    /// <summary>Converts a <see cref="HeldHands"/> right-hand item id back into a <see cref="WeaponCatalog"/> id (<see cref="FistsId"/> when empty).</summary>
    internal static string FromHeldRightId(string? heldItemId) =>
        string.IsNullOrWhiteSpace(heldItemId) ? FistsId : heldItemId;

    /// <summary>Normalizes an off-hand item id for <see cref="HeldHands"/> (<c>null</c> when empty).</summary>
    internal static string? NormalizeOffHandId(string? itemId) =>
        string.IsNullOrWhiteSpace(itemId) ? null : itemId.Trim().ToLowerInvariant();

    /// <summary>Which <see cref="Hands"/> a strike, shot, or close-quarters firearm melee deed occupies in <see cref="Doing"/> (#13194).</summary>
    internal static Hands ActionHandsFor(string? deedOrWeaponId, bool stockAttached = false)
    {
        if (string.IsNullOrWhiteSpace(deedOrWeaponId))
            return Hands.Right;
        if (string.Equals(deedOrWeaponId, "firearm_bayonet_thrust", StringComparison.OrdinalIgnoreCase)
            || string.Equals(deedOrWeaponId, "firearm_buttstock_bash", StringComparison.OrdinalIgnoreCase))
        {
            return Hands.Both;
        }
        if (string.Equals(deedOrWeaponId, "firearm_pistol_whip", StringComparison.OrdinalIgnoreCase))
            return Hands.Right;
        return IsTwoHandedCarry(deedOrWeaponId) || UsesSupportHand(deedOrWeaponId, stockAttached)
            ? Hands.Both
            : Hands.Right;
    }

    // --- Shared RustyWorlds.Holding.HeldItemSpec transition timings (#13194) ---
    internal const float DefaultLowerSeconds = 0.14f;
    internal const float DefaultRaiseSeconds = 0.22f;
    internal const float DefaultRegripSeconds = 0.10f;
    internal const float FirearmRegripSeconds = 0.14f;
    internal const float PistolLowerSeconds = 0.12f;
    internal const float PistolRaiseSeconds = 0.18f;
    internal const float LightBladeLowerSeconds = 0.10f;
    internal const float LightBladeRaiseSeconds = 0.16f;
    internal const float LightBladeRegripSeconds = 0.08f;
    internal const float TwoHandLowerSeconds = 0.16f;
    internal const float TwoHandRaiseSeconds = 0.24f;
    internal const float TwoHandRegripSeconds = 0.14f;
    internal const float OffHandLowerSeconds = 0.10f;
    internal const float OffHandRaiseSeconds = 0.16f;
    internal const float OffHandRegripSeconds = 0.08f;

    /// <summary>Returns the <see cref="HeldItemSpec"/> governing lower, raise, regrip, support-hand, and carry occupancy for any Wandering item (#13194).</summary>
    internal static HeldItemSpec HeldSpecFor(string? item, bool stockAttached = false)
    {
        if (string.IsNullOrWhiteSpace(item) || string.Equals(item, FistsId, StringComparison.OrdinalIgnoreCase))
            return HeldItemSpec.Empty;

        if (UsesSupportHand(item, stockAttached))
        {
            return new HeldItemSpec
            {
                Occupies = Hands.Right,
                UsesSupport = true,
                LowerSeconds = DefaultLowerSeconds,
                RaiseSeconds = DefaultRaiseSeconds,
                RegripSeconds = FirearmRegripSeconds,
                SwitchWhen = SwitchWhen.AfterContact,
            };
        }

        if (IsFirearm(item))
        {
            return new HeldItemSpec
            {
                Occupies = Hands.Right,
                UsesSupport = false,
                LowerSeconds = PistolLowerSeconds,
                RaiseSeconds = PistolRaiseSeconds,
                RegripSeconds = FirearmRegripSeconds,
                SwitchWhen = SwitchWhen.AfterContact,
            };
        }

        if (IsTwoHandedCarry(item))
        {
            return new HeldItemSpec
            {
                Occupies = Hands.Both,
                UsesSupport = false,
                LowerSeconds = TwoHandLowerSeconds,
                RaiseSeconds = TwoHandRaiseSeconds,
                RegripSeconds = TwoHandRegripSeconds,
                SwitchWhen = SwitchWhen.AfterContact,
            };
        }

        if (string.Equals(item, BowieId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item, DirkId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item, SwordBayonetId, StringComparison.OrdinalIgnoreCase))
        {
            return new HeldItemSpec
            {
                Occupies = Hands.Right,
                UsesSupport = false,
                LowerSeconds = LightBladeLowerSeconds,
                RaiseSeconds = LightBladeRaiseSeconds,
                RegripSeconds = LightBladeRegripSeconds,
                SwitchWhen = SwitchWhen.AfterContact,
            };
        }

        if (Find(item) is not null)
        {
            return new HeldItemSpec
            {
                Occupies = Hands.Right,
                UsesSupport = false,
                LowerSeconds = DefaultLowerSeconds,
                RaiseSeconds = DefaultRaiseSeconds,
                RegripSeconds = DefaultRegripSeconds,
                SwitchWhen = SwitchWhen.AfterContact,
            };
        }

        // Off-hand utility props (lantern, buckler, pitch_torch, spyglass, compass, etc.).
        return new HeldItemSpec
        {
            Occupies = Hands.Left,
            UsesSupport = false,
            LowerSeconds = OffHandLowerSeconds,
            RaiseSeconds = OffHandRaiseSeconds,
            RegripSeconds = OffHandRegripSeconds,
            SwitchWhen = SwitchWhen.AfterContact,
        };
    }

    internal static bool SupportsDetachableStock(string? id) =>
        string.Equals(id, DragoonRevolverId, StringComparison.OrdinalIgnoreCase);

    internal static BayonetMountKind BayonetMountFor(string? id) => (id ?? string.Empty).ToLowerInvariant() switch
    {
        FlintlockMusketId or RifledMusketId => BayonetMountKind.Socket,
        MilitaryRifleId => BayonetMountKind.SwordBar,
        BrassBlunderbussId => BayonetMountKind.IntegratedSpring,
        _ => BayonetMountKind.None,
    };

    internal static WeaponDefinition Blade { get; } = new(
        Id: BladeId,
        Name: "Frontier Blade",
        DamageType: DamageType.Cutting,
        Power: 7,
        AccuracyBonus: 18,
        ReachMetres: 2.75f,
        ArcHalfAngleDegrees: 44f,
        WindupSeconds: 0.16f,
        ActiveSeconds: 0.12f,
        RecoverySeconds: 0.26f,
        KnockbackMetres: 0.85f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition Cutlass { get; } = new(
        Id: CutlassId,
        Name: "Naval Cutlass",
        DamageType: DamageType.Cutting,
        Power: 10,
        AccuracyBonus: 15,
        ReachMetres: 2.55f,
        ArcHalfAngleDegrees: 48f,
        WindupSeconds: 0.19f,
        ActiveSeconds: 0.13f,
        RecoverySeconds: 0.29f,
        KnockbackMetres: 1.10f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition Spadroon { get; } = new(
        Id: SpadroonId,
        Name: "Officer's Spadroon",
        DamageType: DamageType.Piercing,
        Power: 8,
        AccuracyBonus: 24,
        ReachMetres: 3.05f,
        ArcHalfAngleDegrees: 30f,
        WindupSeconds: 0.15f,
        ActiveSeconds: 0.11f,
        RecoverySeconds: 0.24f,
        KnockbackMetres: 0.70f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition SwordBayonet { get; } = new(
        Id: SwordBayonetId,
        Name: "Yataghan Sword Bayonet",
        DamageType: DamageType.Cutting,
        Power: 9,
        AccuracyBonus: 21,
        ReachMetres: 2.45f,
        ArcHalfAngleDegrees: 42f,
        WindupSeconds: 0.15f,
        ActiveSeconds: 0.11f,
        RecoverySeconds: 0.24f,
        KnockbackMetres: 0.75f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition Bowie { get; } = new(
        Id: BowieId,
        Name: "Bowie Knife",
        DamageType: DamageType.Cutting,
        Power: 8,
        AccuracyBonus: 20,
        ReachMetres: 2.05f,
        ArcHalfAngleDegrees: 42f,
        WindupSeconds: 0.12f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.20f,
        KnockbackMetres: 0.60f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition Dirk { get; } = new(
        Id: DirkId,
        Name: "Sailor's Dirk",
        DamageType: DamageType.Piercing,
        Power: 6,
        AccuracyBonus: 26,
        ReachMetres: 1.95f,
        ArcHalfAngleDegrees: 32f,
        WindupSeconds: 0.10f,
        ActiveSeconds: 0.09f,
        RecoverySeconds: 0.18f,
        KnockbackMetres: 0.45f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition Hatchet { get; } = new(
        Id: HatchetId,
        Name: "Camp Hatchet",
        DamageType: DamageType.Cutting,
        Power: 12,
        AccuracyBonus: 12,
        ReachMetres: 2.35f,
        ArcHalfAngleDegrees: 38f,
        WindupSeconds: 0.24f,
        ActiveSeconds: 0.14f,
        RecoverySeconds: 0.34f,
        KnockbackMetres: 1.35f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition FellingAxe { get; } = new(
        Id: FellingAxeId,
        Name: "Felling Axe",
        DamageType: DamageType.Cutting,
        Power: 17,
        AccuracyBonus: 8,
        ReachMetres: 2.85f,
        ArcHalfAngleDegrees: 42f,
        WindupSeconds: 0.32f,
        ActiveSeconds: 0.16f,
        RecoverySeconds: 0.42f,
        KnockbackMetres: 1.85f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition Billhook { get; } = new(
        Id: BillhookId,
        Name: "Woodsman's Billhook",
        DamageType: DamageType.Cutting,
        Power: 11,
        AccuracyBonus: 16,
        ReachMetres: 2.45f,
        ArcHalfAngleDegrees: 46f,
        WindupSeconds: 0.20f,
        ActiveSeconds: 0.13f,
        RecoverySeconds: 0.30f,
        KnockbackMetres: 1.15f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition Pickaxe { get; } = new(
        Id: PickaxeId,
        Name: "Miner's Pickaxe",
        DamageType: DamageType.Piercing,
        Power: 14,
        AccuracyBonus: 10,
        ReachMetres: 2.55f,
        ArcHalfAngleDegrees: 32f,
        WindupSeconds: 0.28f,
        ActiveSeconds: 0.14f,
        RecoverySeconds: 0.36f,
        KnockbackMetres: 1.50f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition RockPick { get; } = new(
        Id: RockPickId,
        Name: "Geologist's Rock-Pick",
        DamageType: DamageType.Piercing,
        Power: 9,
        AccuracyBonus: 20,
        ReachMetres: 2.20f,
        ArcHalfAngleDegrees: 34f,
        WindupSeconds: 0.16f,
        ActiveSeconds: 0.11f,
        RecoverySeconds: 0.24f,
        KnockbackMetres: 0.80f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition BlacksmithHammer { get; } = new(
        Id: BlacksmithHammerId,
        Name: "Blacksmith's Hammer",
        DamageType: DamageType.Blunt,
        Power: 14,
        AccuracyBonus: 12,
        ReachMetres: 2.15f,
        ArcHalfAngleDegrees: 40f,
        WindupSeconds: 0.24f,
        ActiveSeconds: 0.13f,
        RecoverySeconds: 0.32f,
        KnockbackMetres: 1.65f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition Handsaw { get; } = new(
        Id: HandsawId,
        Name: "Carpenter's Hand-Saw",
        DamageType: DamageType.Cutting,
        Power: 7,
        AccuracyBonus: 16,
        ReachMetres: 2.25f,
        ArcHalfAngleDegrees: 44f,
        WindupSeconds: 0.17f,
        ActiveSeconds: 0.12f,
        RecoverySeconds: 0.25f,
        KnockbackMetres: 0.65f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition Alpenstock { get; } = new(
        Id: AlpenstockId,
        Name: "Iron-Shod Alpenstock",
        DamageType: DamageType.Blunt,
        Power: 8,
        AccuracyBonus: 22,
        ReachMetres: 3.30f,
        ArcHalfAngleDegrees: 32f,
        WindupSeconds: 0.18f,
        ActiveSeconds: 0.12f,
        RecoverySeconds: 0.28f,
        KnockbackMetres: 1.30f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition Crowbar { get; } = new(
        Id: CrowbarId,
        Name: "Iron Crowbar",
        DamageType: DamageType.Blunt,
        Power: 11,
        AccuracyBonus: 14,
        ReachMetres: 2.50f,
        ArcHalfAngleDegrees: 40f,
        WindupSeconds: 0.21f,
        ActiveSeconds: 0.13f,
        RecoverySeconds: 0.30f,
        KnockbackMetres: 1.45f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition Mattock { get; } = new(
        Id: MattockId,
        Name: "Grubbing Mattock",
        DamageType: DamageType.Cutting,
        Power: 16,
        AccuracyBonus: 9,
        ReachMetres: 2.75f,
        ArcHalfAngleDegrees: 42f,
        WindupSeconds: 0.30f,
        ActiveSeconds: 0.15f,
        RecoverySeconds: 0.40f,
        KnockbackMetres: 1.65f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition Spade { get; } = new(
        Id: SpadeId,
        Name: "Trench Spade",
        DamageType: DamageType.Blunt,
        Power: 11,
        AccuracyBonus: 13,
        ReachMetres: 2.65f,
        ArcHalfAngleDegrees: 44f,
        WindupSeconds: 0.24f,
        ActiveSeconds: 0.14f,
        RecoverySeconds: 0.34f,
        KnockbackMetres: 1.50f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition WoodMaul { get; } = new(
        Id: WoodMaulId,
        Name: "Iron-Banded Maul",
        DamageType: DamageType.Blunt,
        Power: 18,
        AccuracyBonus: 7,
        ReachMetres: 2.60f,
        ArcHalfAngleDegrees: 40f,
        WindupSeconds: 0.34f,
        ActiveSeconds: 0.16f,
        RecoverySeconds: 0.44f,
        KnockbackMetres: 2.10f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition HarbourGaff { get; } = new(
        Id: HarbourGaffId,
        Name: "Harbour Boat-Hook",
        DamageType: DamageType.Piercing,
        Power: 10,
        AccuracyBonus: 20,
        ReachMetres: 3.35f,
        ArcHalfAngleDegrees: 30f,
        WindupSeconds: 0.20f,
        ActiveSeconds: 0.12f,
        RecoverySeconds: 0.30f,
        KnockbackMetres: 1.30f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition FlintlockPistol { get; } = new(
        Id: FlintlockPistolId,
        Name: "Dragoon Flintlock Pistol",
        DamageType: DamageType.Piercing,
        Power: 22,
        AccuracyBonus: 16,
        ReachMetres: 14.0f,
        ArcHalfAngleDegrees: 14f,
        WindupSeconds: 0.14f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.36f,
        KnockbackMetres: 1.60f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition PercussionRifle { get; } = new(
        Id: PercussionRifleId,
        Name: "Plains Percussion Rifle",
        DamageType: DamageType.Piercing,
        Power: 30,
        AccuracyBonus: 28,
        ReachMetres: 32.0f,
        ArcHalfAngleDegrees: 8f,
        WindupSeconds: 0.16f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.42f,
        KnockbackMetres: 2.00f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition PercussionPistol { get; } = new(
        Id: PercussionPistolId,
        Name: "Percussion Belt Pistol",
        DamageType: DamageType.Piercing,
        Power: 23,
        AccuracyBonus: 19,
        ReachMetres: 16.0f,
        ArcHalfAngleDegrees: 13f,
        WindupSeconds: 0.12f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.34f,
        KnockbackMetres: 1.55f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition FlintlockMusket { get; } = new(
        Id: FlintlockMusketId,
        Name: "Frontier Flintlock Musket",
        DamageType: DamageType.Piercing,
        Power: 29,
        AccuracyBonus: 22,
        ReachMetres: 28.0f,
        ArcHalfAngleDegrees: 10f,
        WindupSeconds: 0.18f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.44f,
        KnockbackMetres: 2.15f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition RifledMusket { get; } = new(
        Id: RifledMusketId,
        Name: "1853 Rifled Musket",
        DamageType: DamageType.Piercing,
        Power: 31,
        AccuracyBonus: 27,
        ReachMetres: 36.0f,
        ArcHalfAngleDegrees: 8f,
        WindupSeconds: 0.17f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.42f,
        KnockbackMetres: 2.20f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition MilitaryRifle { get; } = new(
        Id: MilitaryRifleId,
        Name: "Rifleman's Percussion Rifle",
        DamageType: DamageType.Piercing,
        Power: 30,
        AccuracyBonus: 26,
        ReachMetres: 34.0f,
        ArcHalfAngleDegrees: 8f,
        WindupSeconds: 0.16f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.40f,
        KnockbackMetres: 2.05f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition BrassBlunderbuss { get; } = new(
        Id: BrassBlunderbussId,
        Name: "Naval Brass Blunderbuss",
        DamageType: DamageType.Piercing,
        Power: 33,
        AccuracyBonus: 14,
        ReachMetres: 12.0f,
        ArcHalfAngleDegrees: 24f,
        WindupSeconds: 0.17f,
        ActiveSeconds: 0.11f,
        RecoverySeconds: 0.44f,
        KnockbackMetres: 2.60f,
        MaxTargetsPerSwing: 3,
        HasMesh: true);

    internal static WeaponDefinition CavalryCarbine { get; } = new(
        Id: CavalryCarbineId,
        Name: "Percussion Cavalry Carbine",
        DamageType: DamageType.Piercing,
        Power: 26,
        AccuracyBonus: 22,
        ReachMetres: 24.0f,
        ArcHalfAngleDegrees: 11f,
        WindupSeconds: 0.14f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.36f,
        KnockbackMetres: 1.80f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition DoubleBarrelFowler { get; } = new(
        Id: DoubleBarrelFowlerId,
        Name: "Double-Barrel Fowler",
        DamageType: DamageType.Piercing,
        Power: 34,
        AccuracyBonus: 18,
        ReachMetres: 18.0f,
        ArcHalfAngleDegrees: 18f,
        WindupSeconds: 0.15f,
        ActiveSeconds: 0.11f,
        RecoverySeconds: 0.38f,
        KnockbackMetres: 2.40f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    internal static WeaponDefinition PercussionRevolver { get; } = new(
        Id: PercussionRevolverId,
        Name: "Navy Percussion Revolver",
        DamageType: DamageType.Piercing,
        Power: 20,
        AccuracyBonus: 22,
        ReachMetres: 18.0f,
        ArcHalfAngleDegrees: 12f,
        WindupSeconds: 0.11f,
        ActiveSeconds: 0.09f,
        RecoverySeconds: 0.28f,
        KnockbackMetres: 1.35f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition KentuckyRifle { get; } = new(
        Id: KentuckyRifleId,
        Name: "Kentucky Long Rifle",
        DamageType: DamageType.Piercing,
        Power: 28,
        AccuracyBonus: 32,
        ReachMetres: 40.0f,
        ArcHalfAngleDegrees: 7f,
        WindupSeconds: 0.17f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.44f,
        KnockbackMetres: 1.85f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition DragoonRevolver { get; } = new(
        Id: DragoonRevolverId,
        Name: "1848 Dragoon Revolver",
        DamageType: DamageType.Piercing,
        Power: 25,
        AccuracyBonus: 20,
        ReachMetres: 22.0f,
        ArcHalfAngleDegrees: 12f,
        WindupSeconds: 0.13f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.34f,
        KnockbackMetres: 1.75f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition PepperboxRevolver { get; } = new(
        Id: PepperboxRevolverId,
        Name: "6-Barrel Pepperbox",
        DamageType: DamageType.Piercing,
        Power: 16,
        AccuracyBonus: 12,
        ReachMetres: 10.0f,
        ArcHalfAngleDegrees: 18f,
        WindupSeconds: 0.10f,
        ActiveSeconds: 0.09f,
        RecoverySeconds: 0.26f,
        KnockbackMetres: 1.05f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition PocketDerringer { get; } = new(
        Id: PocketDerringerId,
        Name: "Philadelphia Derringer",
        DamageType: DamageType.Piercing,
        Power: 19,
        AccuracyBonus: 10,
        ReachMetres: 8.0f,
        ArcHalfAngleDegrees: 16f,
        WindupSeconds: 0.09f,
        ActiveSeconds: 0.08f,
        RecoverySeconds: 0.26f,
        KnockbackMetres: 1.25f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition CoachGun { get; } = new(
        Id: CoachGunId,
        Name: "Percussion Coach Gun",
        DamageType: DamageType.Piercing,
        Power: 30,
        AccuracyBonus: 14,
        ReachMetres: 18.0f,
        ArcHalfAngleDegrees: 22f,
        WindupSeconds: 0.14f,
        ActiveSeconds: 0.11f,
        RecoverySeconds: 0.36f,
        KnockbackMetres: 2.35f,
        MaxTargetsPerSwing: 3,
        HasMesh: true);

    internal static WeaponDefinition BreechCarbine { get; } = new(
        Id: BreechCarbineId,
        Name: "Falling-Block Breech Carbine",
        DamageType: DamageType.Piercing,
        Power: 28,
        AccuracyBonus: 26,
        ReachMetres: 36.0f,
        ArcHalfAngleDegrees: 10f,
        WindupSeconds: 0.14f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.30f,
        KnockbackMetres: 1.85f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition DuelingPistol { get; } = new(
        Id: DuelingPistolId,
        Name: "Saw-Handle Dueling Pistol",
        DamageType: DamageType.Piercing,
        Power: 22,
        AccuracyBonus: 30,
        ReachMetres: 24.0f,
        ArcHalfAngleDegrees: 10f,
        WindupSeconds: 0.11f,
        ActiveSeconds: 0.09f,
        RecoverySeconds: 0.30f,
        KnockbackMetres: 1.40f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition RevolvingRifle { get; } = new(
        Id: RevolvingRifleId,
        Name: "Sidehammer Revolving Rifle",
        DamageType: DamageType.Piercing,
        Power: 27,
        AccuracyBonus: 24,
        ReachMetres: 34.0f,
        ArcHalfAngleDegrees: 11f,
        WindupSeconds: 0.15f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.32f,
        KnockbackMetres: 1.75f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition Spear { get; } = new(
        Id: SpearId,
        Name: "Boar Spear",
        DamageType: DamageType.Piercing,
        Power: 9,
        AccuracyBonus: 24,
        ReachMetres: 3.65f,
        ArcHalfAngleDegrees: 24f,
        WindupSeconds: 0.19f,
        ActiveSeconds: 0.12f,
        RecoverySeconds: 0.30f,
        KnockbackMetres: 1.05f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    internal static WeaponDefinition Fists { get; } = new(
        Id: FistsId,
        Name: "Unarmed",
        DamageType: DamageType.Blunt,
        Power: 0,
        AccuracyBonus: 0,
        ReachMetres: 2.15f,
        ArcHalfAngleDegrees: 36f,
        WindupSeconds: 0.12f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.22f,
        KnockbackMetres: 0.45f,
        MaxTargetsPerSwing: 1,
        HasMesh: false);

    internal static IReadOnlyList<WeaponDefinition> All { get; } =
        [Blade, Cutlass, Spadroon, SwordBayonet, Bowie, Dirk, Hatchet, FellingAxe, Billhook, Pickaxe, RockPick, BlacksmithHammer, Handsaw, Alpenstock, Crowbar, Mattock, Spade, WoodMaul, HarbourGaff, FlintlockPistol, PercussionPistol, PercussionRifle, KentuckyRifle, FlintlockMusket, RifledMusket, MilitaryRifle, BrassBlunderbuss, CavalryCarbine, DoubleBarrelFowler, PercussionRevolver, DragoonRevolver, PepperboxRevolver, PocketDerringer, CoachGun, BreechCarbine, DuelingPistol, RevolvingRifle, Spear, Fists];

    internal static WeaponDefinition? Find(string id) =>
        All.FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));

    internal static WeaponDefinition NextAfter(WeaponDefinition current)
    {
        for (int i = 0; i < All.Count; i++)
        {
            if (All[i].Id == current.Id)
                return All[(i + 1) % All.Count];
        }
        return Blade;
    }
}
