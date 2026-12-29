namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Mechanical reloading family shared across Wandering's 19th-century black-powder firearms (#12145).</summary>
internal enum FirearmReloadFamily
{
    /// <summary>External flintlock muzzleloader: charge -> ram -> return rod -> prime pan -> close pan -> cock -> recover.</summary>
    FlintlockMuzzle = 0,

    /// <summary>Single-barrel percussion muzzleloader: charge -> ram -> return rod -> cap -> cock -> recover.</summary>
    PercussionMuzzle = 1,

    /// <summary>Twin-barrel percussion shotgun/fowler (2 barrels): fires right then left, reloads 1 or 2 barrels sequentially.</summary>
    DoublePercussion = 2,

    /// <summary>Sharps-style falling-block breechloader: open breech -> insert linen cartridge -> close breech -> cap -> cock -> recover.</summary>
    FallingBlockBreech = 3,

    /// <summary>Cap-and-ball revolver or revolving rifle: half-cock -> charge &amp; seat chambers -> cap nipples -> recover.</summary>
    CapAndBallRevolver = 4,
}

/// <summary>Reserve black-powder ammunition pool drawn from during firearm reloads (#12145).</summary>
internal enum FirearmAmmoPool
{
    FlintlockBall = 0,
    PercussionBall = 1,
    RevolverBall = 2,
    ScatterShot = 3,
}

/// <summary>Close-quarters firearm melee mode used by <c>gun-melee</c> (<c>KeyZ</c> / D-pad Right).</summary>
internal enum FirearmMeleeKind
{
    PistolWhip = 0,
    ButtstockBash = 1,
    BayonetThrust = 2,
}

/// <summary>
/// Complete mechanical, reload, handling, and ballistic specification for one of Wandering's 18 black-powder firearms (#12145).
/// Linked 1:1 with <see cref="WeaponCatalog"/> and <see cref="PowderWeaponSpecs"/>.
/// </summary>
internal sealed record FirearmSpec(
    int Code,
    string WeaponId,
    string Label,
    FirearmReloadFamily ReloadFamily,
    FirearmAmmoPool AmmoPool,
    int Capacity,
    float ReloadSeconds,
    float RecoverySeconds,
    float IgnitionDelaySeconds,
    float MuzzleVelocityMetresPerSecond,
    float GravityMetresPerSecondSq,
    float DragPerMetre,
    int PelletCount,
    float PelletSpreadDegrees,
    float PenetrationPower,
    float Impulse,
    float MaxRangeMetres,
    bool IsLongarm,
    bool HasCylinderGap,
    bool UsesPercussionCap)
{
    /// <summary>True when this firearm has twin side-by-side barrels (<c>fire</c> right, <c>fire_left</c> left).</summary>
    internal bool IsDoubleBarrel => ReloadFamily == FirearmReloadFamily.DoublePercussion && Capacity == 2;

    /// <summary>True when this firearm indexes a rotating cylinder or multi-barrel cluster on every shot.</summary>
    internal bool IsRevolving => ReloadFamily == FirearmReloadFamily.CapAndBallRevolver;

    /// <summary>Per-unit reload seconds for multi-chamber or double-barrel firearms.</summary>
    internal float SecondsPerUnit => Capacity > 1 ? ReloadSeconds / Capacity : ReloadSeconds;
}

/// <summary>
/// Authoritative catalog of all 18 Wandering firearms, their reload timelines, handling gates, and ballistic curves (#12145).
/// </summary>
internal static class FirearmSpecs
{
    internal const int StartingFlintlockBall = 24;
    internal const int StartingPercussionBall = 30;
    internal const int StartingRevolverBall = 36;
    internal const int StartingScatterShot = 20;

    internal const float StandardGravity = 9.81f;
    private const float FlintlockIgnitionDelay = 0.040f;
    private const float HeavyFlintlockIgnitionDelay = 0.045f;
    private const float PistolFlintlockIgnitionDelay = 0.035f;

    internal static IReadOnlyList<FirearmSpec> All { get; } =
    [
        // --- Flintlock muzzleloaders (pan ignition delay, smoothbore/long-rifle ballistics) ---
        new(0, WeaponCatalog.FlintlockPistolId, "Flintlock Pistol",
            FirearmReloadFamily.FlintlockMuzzle, FirearmAmmoPool.FlintlockBall,
            Capacity: 1, ReloadSeconds: 4.10f, RecoverySeconds: 0.62f, IgnitionDelaySeconds: FlintlockIgnitionDelay,
            MuzzleVelocityMetresPerSecond: 145f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0065f,
            PelletCount: 1, PelletSpreadDegrees: 1.6f, PenetrationPower: 2.2f, Impulse: 9f, MaxRangeMetres: 48f,
            IsLongarm: false, HasCylinderGap: false, UsesPercussionCap: false),

        new(1, WeaponCatalog.DuelingPistolId, "Saw-Handle Dueling Pistol",
            FirearmReloadFamily.FlintlockMuzzle, FirearmAmmoPool.FlintlockBall,
            Capacity: 1, ReloadSeconds: 3.90f, RecoverySeconds: 0.56f, IgnitionDelaySeconds: PistolFlintlockIgnitionDelay,
            MuzzleVelocityMetresPerSecond: 168f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0052f,
            PelletCount: 1, PelletSpreadDegrees: 0.65f, PenetrationPower: 2.6f, Impulse: 10f, MaxRangeMetres: 64f,
            IsLongarm: false, HasCylinderGap: false, UsesPercussionCap: false),

        new(2, WeaponCatalog.FlintlockMusketId, "Brown Bess Flintlock Musket",
            FirearmReloadFamily.FlintlockMuzzle, FirearmAmmoPool.FlintlockBall,
            Capacity: 1, ReloadSeconds: 5.40f, RecoverySeconds: 0.86f, IgnitionDelaySeconds: HeavyFlintlockIgnitionDelay,
            MuzzleVelocityMetresPerSecond: 215f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0054f,
            PelletCount: 1, PelletSpreadDegrees: 1.4f, PenetrationPower: 4.6f, Impulse: 22f, MaxRangeMetres: 95f,
            IsLongarm: true, HasCylinderGap: false, UsesPercussionCap: false),

        new(3, WeaponCatalog.KentuckyRifleId, "Kentucky Long Rifle",
            FirearmReloadFamily.FlintlockMuzzle, FirearmAmmoPool.FlintlockBall,
            Capacity: 1, ReloadSeconds: 5.80f, RecoverySeconds: 0.84f, IgnitionDelaySeconds: FlintlockIgnitionDelay,
            MuzzleVelocityMetresPerSecond: 270f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0034f,
            PelletCount: 1, PelletSpreadDegrees: 0.35f, PenetrationPower: 5.2f, Impulse: 19f, MaxRangeMetres: 150f,
            IsLongarm: true, HasCylinderGap: false, UsesPercussionCap: false),

        new(4, WeaponCatalog.BrassBlunderbussId, "Naval Brass Blunderbuss",
            FirearmReloadFamily.FlintlockMuzzle, FirearmAmmoPool.ScatterShot,
            Capacity: 1, ReloadSeconds: 4.90f, RecoverySeconds: 0.92f, IgnitionDelaySeconds: HeavyFlintlockIgnitionDelay,
            MuzzleVelocityMetresPerSecond: 155f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0110f,
            PelletCount: 8, PelletSpreadDegrees: 8.5f, PenetrationPower: 1.9f, Impulse: 28f, MaxRangeMetres: 36f,
            IsLongarm: true, HasCylinderGap: false, UsesPercussionCap: false),

        // --- Single-barrel percussion muzzleloaders (instant cap ignition) ---
        new(5, WeaponCatalog.PocketDerringerId, "Philadelphia Derringer",
            FirearmReloadFamily.PercussionMuzzle, FirearmAmmoPool.PercussionBall,
            Capacity: 1, ReloadSeconds: 2.90f, RecoverySeconds: 0.48f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 125f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0082f,
            PelletCount: 1, PelletSpreadDegrees: 2.2f, PenetrationPower: 1.8f, Impulse: 7.5f, MaxRangeMetres: 30f,
            IsLongarm: false, HasCylinderGap: false, UsesPercussionCap: true),

        new(6, WeaponCatalog.PercussionPistolId, "Percussion Belt Pistol",
            FirearmReloadFamily.PercussionMuzzle, FirearmAmmoPool.PercussionBall,
            Capacity: 1, ReloadSeconds: 3.40f, RecoverySeconds: 0.56f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 158f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0060f,
            PelletCount: 1, PelletSpreadDegrees: 1.35f, PenetrationPower: 2.5f, Impulse: 10.5f, MaxRangeMetres: 52f,
            IsLongarm: false, HasCylinderGap: false, UsesPercussionCap: true),

        new(7, WeaponCatalog.CavalryCarbineId, "Cavalry Percussion Carbine",
            FirearmReloadFamily.PercussionMuzzle, FirearmAmmoPool.PercussionBall,
            Capacity: 1, ReloadSeconds: 4.10f, RecoverySeconds: 0.72f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 210f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0048f,
            PelletCount: 1, PelletSpreadDegrees: 0.95f, PenetrationPower: 4.0f, Impulse: 17f, MaxRangeMetres: 105f,
            IsLongarm: true, HasCylinderGap: false, UsesPercussionCap: true),

        new(8, WeaponCatalog.PercussionRifleId, "Hawken Percussion Rifle",
            FirearmReloadFamily.PercussionMuzzle, FirearmAmmoPool.PercussionBall,
            Capacity: 1, ReloadSeconds: 4.60f, RecoverySeconds: 0.78f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 255f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0036f,
            PelletCount: 1, PelletSpreadDegrees: 0.45f, PenetrationPower: 5.0f, Impulse: 20f, MaxRangeMetres: 140f,
            IsLongarm: true, HasCylinderGap: false, UsesPercussionCap: true),

        new(9, WeaponCatalog.MilitaryRifleId, "Pattern Military Rifle",
            FirearmReloadFamily.PercussionMuzzle, FirearmAmmoPool.PercussionBall,
            Capacity: 1, ReloadSeconds: 4.70f, RecoverySeconds: 0.80f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 262f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0035f,
            PelletCount: 1, PelletSpreadDegrees: 0.42f, PenetrationPower: 5.4f, Impulse: 21f, MaxRangeMetres: 145f,
            IsLongarm: true, HasCylinderGap: false, UsesPercussionCap: true),

        new(10, WeaponCatalog.RifledMusketId, "1853 Rifled Musket",
            FirearmReloadFamily.PercussionMuzzle, FirearmAmmoPool.PercussionBall,
            Capacity: 1, ReloadSeconds: 4.85f, RecoverySeconds: 0.84f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 272f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0033f,
            PelletCount: 1, PelletSpreadDegrees: 0.40f, PenetrationPower: 5.8f, Impulse: 23f, MaxRangeMetres: 155f,
            IsLongarm: true, HasCylinderGap: false, UsesPercussionCap: true),

        // --- Twin-barrel percussion shotguns/fowlers (2 barrels, scatter pellets) ---
        new(11, WeaponCatalog.DoubleBarrelFowlerId, "Double-Barrel Fowler",
            FirearmReloadFamily.DoublePercussion, FirearmAmmoPool.ScatterShot,
            Capacity: 2, ReloadSeconds: 6.40f, RecoverySeconds: 0.62f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 178f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0092f,
            PelletCount: 7, PelletSpreadDegrees: 5.2f, PenetrationPower: 2.1f, Impulse: 22f, MaxRangeMetres: 52f,
            IsLongarm: true, HasCylinderGap: false, UsesPercussionCap: true),

        new(12, WeaponCatalog.CoachGunId, "Percussion Coach Gun",
            FirearmReloadFamily.DoublePercussion, FirearmAmmoPool.ScatterShot,
            Capacity: 2, ReloadSeconds: 5.80f, RecoverySeconds: 0.58f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 165f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0102f,
            PelletCount: 9, PelletSpreadDegrees: 7.4f, PenetrationPower: 2.0f, Impulse: 26f, MaxRangeMetres: 42f,
            IsLongarm: true, HasCylinderGap: false, UsesPercussionCap: true),

        // --- Falling-block breech-loader (Sharps 1859 — fast linen cartridge reload) ---
        new(13, WeaponCatalog.BreechCarbineId, "Falling-Block Breech Carbine",
            FirearmReloadFamily.FallingBlockBreech, FirearmAmmoPool.PercussionBall,
            Capacity: 1, ReloadSeconds: 2.65f, RecoverySeconds: 0.68f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 268f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0036f,
            PelletCount: 1, PelletSpreadDegrees: 0.55f, PenetrationPower: 5.2f, Impulse: 20f, MaxRangeMetres: 140f,
            IsLongarm: true, HasCylinderGap: false, UsesPercussionCap: true),

        // --- Cap-and-ball revolvers & revolving rifle (multi-chamber cylinder + gap vent) ---
        new(14, WeaponCatalog.PercussionRevolverId, "Navy Percussion Revolver",
            FirearmReloadFamily.CapAndBallRevolver, FirearmAmmoPool.RevolverBall,
            Capacity: 6, ReloadSeconds: 5.40f, RecoverySeconds: 0.44f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 175f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0056f,
            PelletCount: 1, PelletSpreadDegrees: 0.90f, PenetrationPower: 2.7f, Impulse: 11f, MaxRangeMetres: 68f,
            IsLongarm: false, HasCylinderGap: true, UsesPercussionCap: true),

        new(15, WeaponCatalog.DragoonRevolverId, "1848 Dragoon Revolver",
            FirearmReloadFamily.CapAndBallRevolver, FirearmAmmoPool.RevolverBall,
            Capacity: 6, ReloadSeconds: 5.70f, RecoverySeconds: 0.50f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 196f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0050f,
            PelletCount: 1, PelletSpreadDegrees: 0.80f, PenetrationPower: 3.4f, Impulse: 14.5f, MaxRangeMetres: 82f,
            IsLongarm: false, HasCylinderGap: true, UsesPercussionCap: true),

        new(16, WeaponCatalog.PepperboxRevolverId, "6-Barrel Pepperbox",
            FirearmReloadFamily.CapAndBallRevolver, FirearmAmmoPool.RevolverBall,
            Capacity: 6, ReloadSeconds: 4.80f, RecoverySeconds: 0.40f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 138f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0078f,
            PelletCount: 1, PelletSpreadDegrees: 2.1f, PenetrationPower: 1.9f, Impulse: 8.5f, MaxRangeMetres: 36f,
            IsLongarm: false, HasCylinderGap: false, UsesPercussionCap: true),

        new(17, WeaponCatalog.RevolvingRifleId, "Sidehammer Revolving Rifle",
            FirearmReloadFamily.CapAndBallRevolver, FirearmAmmoPool.RevolverBall,
            Capacity: 5, ReloadSeconds: 5.20f, RecoverySeconds: 0.54f, IgnitionDelaySeconds: 0f,
            MuzzleVelocityMetresPerSecond: 242f, GravityMetresPerSecondSq: StandardGravity, DragPerMetre: 0.0040f,
            PelletCount: 1, PelletSpreadDegrees: 0.65f, PenetrationPower: 4.6f, Impulse: 18f, MaxRangeMetres: 125f,
            IsLongarm: true, HasCylinderGap: true, UsesPercussionCap: true),
    ];

    private static readonly Dictionary<string, FirearmSpec> ById =
        All.ToDictionary(spec => spec.WeaponId, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<int, FirearmSpec> ByCode =
        All.ToDictionary(spec => spec.Code);

    internal static bool TryGet(string? weaponId, out FirearmSpec spec)
    {
        if (string.IsNullOrWhiteSpace(weaponId))
        {
            spec = null!;
            return false;
        }

        return ById.TryGetValue(weaponId, out spec!);
    }

    internal static bool TryGetByCode(int code, out FirearmSpec spec) => ByCode.TryGetValue(code, out spec!);

    internal static FirearmSpec Get(string weaponId) =>
        TryGet(weaponId, out FirearmSpec spec)
            ? spec
            : throw new KeyNotFoundException($"Unknown firearm '{weaponId}'.");

    internal static int StartingReserveFor(FirearmAmmoPool pool) => pool switch
    {
        FirearmAmmoPool.FlintlockBall => StartingFlintlockBall,
        FirearmAmmoPool.PercussionBall => StartingPercussionBall,
        FirearmAmmoPool.RevolverBall => StartingRevolverBall,
        FirearmAmmoPool.ScatterShot => StartingScatterShot,
        _ => StartingPercussionBall,
    };

    internal static string PoolLabel(FirearmAmmoPool pool) => pool switch
    {
        FirearmAmmoPool.FlintlockBall => "flintlock ball",
        FirearmAmmoPool.PercussionBall => "percussion ball",
        FirearmAmmoPool.RevolverBall => "revolver ball",
        FirearmAmmoPool.ScatterShot => "buck-and-ball",
        _ => "shot",
    };

    /// <summary>Returns the close-quarters melee weapon profile for a firearm given whether its bayonet or stock is fitted.</summary>
    internal static (FirearmMeleeKind Kind, WeaponDefinition Profile) MeleeProfileFor(string weaponId, bool bayonetFixed, bool stockAttached)
    {
        if (bayonetFixed && WeaponCatalog.BayonetMountFor(weaponId) != BayonetMountKind.None)
        {
            return (FirearmMeleeKind.BayonetThrust, BayonetThrustDefinition);
        }

        bool shouldered = (TryGet(weaponId, out FirearmSpec spec) && spec.IsLongarm) || stockAttached;
        return shouldered
            ? (FirearmMeleeKind.ButtstockBash, ButtstockBashDefinition)
            : (FirearmMeleeKind.PistolWhip, PistolWhipDefinition);
    }

    /// <summary>Resolves a firearm close-quarters melee profile by its weapon id (for <see cref="RustyWorlds.Actors.Strikes.Restore"/>, #13157/#13182).</summary>
    internal static WeaponDefinition? FindMeleeProfile(string id)
    {
        if (string.Equals(id, BayonetThrustDefinition.Id, StringComparison.OrdinalIgnoreCase))
            return BayonetThrustDefinition;
        if (string.Equals(id, ButtstockBashDefinition.Id, StringComparison.OrdinalIgnoreCase))
            return ButtstockBashDefinition;
        if (string.Equals(id, PistolWhipDefinition.Id, StringComparison.OrdinalIgnoreCase))
            return PistolWhipDefinition;
        return null;
    }

    private static WeaponDefinition BayonetThrustDefinition { get; } = new(
        Id: "firearm_bayonet_thrust",
        Name: "Bayonet Thrust",
        DamageType: Rpg.DamageType.Piercing,
        Power: 13,
        AccuracyBonus: 24,
        ReachMetres: 3.15f,
        ArcHalfAngleDegrees: 24f,
        WindupSeconds: 0.14f,
        ActiveSeconds: 0.11f,
        RecoverySeconds: 0.28f,
        KnockbackMetres: 1.25f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);

    private static WeaponDefinition ButtstockBashDefinition { get; } = new(
        Id: "firearm_buttstock_bash",
        Name: "Buttstock Bash",
        DamageType: Rpg.DamageType.Blunt,
        Power: 9,
        AccuracyBonus: 14,
        ReachMetres: 2.25f,
        ArcHalfAngleDegrees: 42f,
        WindupSeconds: 0.16f,
        ActiveSeconds: 0.12f,
        RecoverySeconds: 0.30f,
        KnockbackMetres: 1.85f,
        MaxTargetsPerSwing: 2,
        HasMesh: true);

    private static WeaponDefinition PistolWhipDefinition { get; } = new(
        Id: "firearm_pistol_whip",
        Name: "Pistol Whip",
        DamageType: Rpg.DamageType.Blunt,
        Power: 7,
        AccuracyBonus: 18,
        ReachMetres: 1.95f,
        ArcHalfAngleDegrees: 44f,
        WindupSeconds: 0.11f,
        ActiveSeconds: 0.10f,
        RecoverySeconds: 0.22f,
        KnockbackMetres: 1.15f,
        MaxTargetsPerSwing: 1,
        HasMesh: true);
}
