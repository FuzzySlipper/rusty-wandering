namespace CraftSurvive.Game.Modules.Combat;

/// <summary>How a 19th-century black-powder firearm ignites its charge (#12436).</summary>
internal enum PowderIgnitionKind
{
    /// <summary>Priming pan flashes upward first, then the main barrel charge fires ~0.04 s later.</summary>
    Flintlock = 0,
    /// <summary>Caplock percussion ignition: one crisp barrel discharge per pull.</summary>
    Percussion = 1,
    /// <summary>Cap-and-ball revolving cylinder: one crisp barrel discharge per pull.</summary>
    Revolver = 2,
    /// <summary>Multi-barrel percussion pepperbox: one short, wide-spark discharge per pull.</summary>
    Pepperbox = 3,
    /// <summary>Blunderbuss / fowler / coach gun: heavy broad plume fanning out wider than a single rifle ball.</summary>
    Scatter = 4,
}

/// <summary>
/// Black-powder smoke, muzzle flash, spark, and indoor-heat specification for one firearm in <see cref="WeaponCatalog"/>.
/// Lengths are metres, powder loads are grams (matching <c>engine.PowderSmoke</c>'s physical scale: 0.5 g pan, ~4-5 g
/// pistol/revolver, ~8-10 g musket/rifle, ~11-14 g scatter gun), and heat is joules for indoor <c>engine.Smoke</c> puffs.
/// </summary>
internal sealed record PowderWeaponSpec(
    string WeaponId,
    PowderIgnitionKind Ignition,
    float PanGrams,
    float PanDelaySeconds,
    float BarrelGrams,
    float MuzzleForwardMetres,
    float MuzzleRightMetres,
    float MuzzleDownMetres,
    float FlashSizeMetres,
    uint SparkCount,
    float SpreadDegrees,
    int PlumeLobes,
    float IndoorHeatJoules)
{
    /// <summary>True when this arm primes an external flintlock pan before firing the main barrel charge.</summary>
    internal bool HasFlintlockPan => PanGrams > 0f && PanDelaySeconds > 0f;

    /// <summary>Total black powder burnt by one full pull (pan + barrel).</summary>
    internal float TotalGrams => PanGrams + BarrelGrams;
}

/// <summary>Which target sightlines passed solid-geometry occlusion in <c>CreatureModule.Sense</c> (R12436-2).</summary>
[Flags]
internal enum SightLineMask : byte
{
    None = 0,
    Middle = 1 << 0,
    Eyes = 1 << 1,
    Both = Middle | Eyes,
}

/// <summary>
/// Named tuning constants and pure rules for Wandering's black-powder smoke, charges, indoor routing, and sight blocking (#12436).
/// </summary>
internal static class PowderSmokeRules
{
    /// <summary>
    /// Light transmittance (0..1 from <c>engine.PowderSmoke.ReadAlong</c> and <c>IndoorSmokeModule.VisibilityThroughSmoke</c>)
    /// below which sighted creatures lose sight of their quarry behind smoke.
    /// <para>
    /// The Engine's <c>docs/powder-smoke.md</c> notes a human figure is barely made out down to ~0.05 transmittance;
    /// setting Wandering's default threshold to <c>0.18</c> makes a dense musket bank or volley reliably break line of
    /// sight while thin drifting wisps remain see-through. Tune this single constant to make smoke more or less forgiving.
    /// </para>
    /// </summary>
    internal const float SightHiddenBelow = 0.18f;

    /// <summary>Duration of a muzzle or charge flash point light in seconds (lets smoke take the flash light).</summary>
    internal const float FlashLightSeconds = 0.10f;

    /// <summary>Duration of a flintlock priming-pan flash light in seconds.</summary>
    internal const float PanFlashLightSeconds = 0.06f;

    /// <summary>Power-law fade exponent for muzzle flash point lights (matches Engine skirmish look).</summary>
    internal const float FlashLightFadeExponent = 2.2f;

    /// <summary>Warm incandescent black-powder flash light colour (linear RGB).</summary>
    internal const float FlashColorR = 1.0f;
    internal const float FlashColorG = 0.62f;
    internal const float FlashColorB = 0.28f;

    /// <summary>Muzzle flash size for a flintlock priming pan puff in metres.</summary>
    internal const float PanFlashSizeMetres = 0.24f;

    /// <summary>Spark count emitted from a flintlock frizzen/pan strike.</summary>
    internal const uint PanSparkCount = 14u;

    /// <summary>Indoor smoke mass fraction of burnt black powder routed into room-respecting <c>engine.Smoke</c>.</summary>
    internal const float IndoorSmokeFraction = 0.55f;

    /// <summary>Half-extent (metres) of an indoor firearm puff injected into <c>engine.Smoke</c>.</summary>
    internal const float IndoorShotPuffHalfExtent = 0.45f;

    /// <summary>Minimum and maximum powder charge radius clamped for charge-smoke scaling (metres).</summary>
    internal const float MinChargeRadiusMetres = 0.5f;
    internal const float MaxChargeRadiusMetres = 8.0f;

    /// <summary>Base powder mass (grams) for a radius-1 blasting charge; scales with radius squared so radius 2 ~ 320 g, radius 3 ~ 650 g.</summary>
    internal const float ChargeBaseGrams = 95f;
    internal const float ChargeRadiusExponent = 1.75f;

    /// <summary>Joules per gram of black powder converted to sensible air heat when detonating or firing indoors.</summary>
    internal const float IndoorJoulesPerGram = 1_800f;

    /// <summary>Default smoke policy values (zeros use Engine black-powder defaults: 2.2 m^2/g, 420 s half-life, 384 clouds).</summary>
    internal const float DefaultHidesPerGram = 0f;
    internal const float DefaultHalfLifeSeconds = 0f;
    internal const uint DefaultMostClouds = 0u;

    /// <summary>Returns whether a combined transmittance <paramref name="seen"/> (0..1) hides a target from sighted creatures.</summary>
    internal static bool HidesTarget(float seen) => seen < SightHiddenBelow;

    /// <summary>
    /// Returns true only when at least one sightline that already passed solid-geometry occlusion
    /// (<paramref name="clearLines"/>) also passes smoke transmittance (<c>&gt;= SightHiddenBelow</c>).
    /// A ray blocked by solid cover never rescues a smoke-obscured ray (R12436-2).
    /// </summary>
    internal static bool SeesThroughSmoke(SightLineMask clearLines, float middleTransmittance, float eyesTransmittance) =>
        ((clearLines & SightLineMask.Middle) != 0 && !HidesTarget(middleTransmittance))
        || ((clearLines & SightLineMask.Eyes) != 0 && !HidesTarget(eyesTransmittance));

    /// <summary>Powder mass in grams for a blasting charge of <paramref name="radiusMetres"/>.</summary>
    internal static float ChargeGramsForRadius(float radiusMetres)
    {
        float clamped = Math.Clamp(radiusMetres, MinChargeRadiusMetres, MaxChargeRadiusMetres);
        return ChargeBaseGrams * MathF.Pow(clamped, ChargeRadiusExponent);
    }

    /// <summary>Visual flash size (metres) for a blasting charge of <paramref name="radiusMetres"/>.</summary>
    internal static float ChargeFlashSizeForRadius(float radiusMetres)
    {
        float clamped = Math.Clamp(radiusMetres, MinChargeRadiusMetres, MaxChargeRadiusMetres);
        return Math.Clamp(0.95f + (clamped * 0.45f), 1.0f, 3.8f);
    }

    /// <summary>Indoor smoke mass (grams) emitted into <c>engine.Smoke</c> for <paramref name="powderGrams"/> of burnt powder.</summary>
    internal static float IndoorSmokeGrams(float powderGrams) => MathF.Max(0.1f, powderGrams * IndoorSmokeFraction);

    /// <summary>Indoor heat (joules) emitted into <c>engine.Smoke</c> for <paramref name="powderGrams"/> of burnt powder.</summary>
    internal static float IndoorHeatJoules(float powderGrams) => MathF.Max(500f, powderGrams * IndoorJoulesPerGram);
}

/// <summary>
/// Complete black-powder specifications for every firearm in <see cref="WeaponCatalog"/> (all 18 firearms).
/// Non-powder weapons (swords, axes, tools, spears, fists) return false from <see cref="TryGet"/>.
/// </summary>
internal static class PowderWeaponSpecs
{
    private const float PanDelayShort = 0.035f;
    private const float PanDelayStandard = 0.040f;
    private const float PanDelayMusket = 0.045f;

    internal static IReadOnlyList<PowderWeaponSpec> All { get; } =
    [
        // --- Flintlocks (pan puff upward + delayed main barrel shot) ---
        new(WeaponCatalog.FlintlockPistolId, PowderIgnitionKind.Flintlock,
            PanGrams: 0.50f, PanDelaySeconds: PanDelayStandard, BarrelGrams: 4.5f,
            MuzzleForwardMetres: 0.72f, MuzzleRightMetres: 0.16f, MuzzleDownMetres: 0.10f,
            FlashSizeMetres: 0.54f, SparkCount: 26u, SpreadDegrees: 14f, PlumeLobes: 1, IndoorHeatJoules: 9_000f),

        new(WeaponCatalog.DuelingPistolId, PowderIgnitionKind.Flintlock,
            PanGrams: 0.45f, PanDelaySeconds: PanDelayShort, BarrelGrams: 4.2f,
            MuzzleForwardMetres: 0.76f, MuzzleRightMetres: 0.15f, MuzzleDownMetres: 0.09f,
            FlashSizeMetres: 0.50f, SparkCount: 22u, SpreadDegrees: 10f, PlumeLobes: 1, IndoorHeatJoules: 8_400f),

        new(WeaponCatalog.FlintlockMusketId, PowderIgnitionKind.Flintlock,
            PanGrams: 0.60f, PanDelaySeconds: PanDelayMusket, BarrelGrams: 9.5f,
            MuzzleForwardMetres: 1.32f, MuzzleRightMetres: 0.18f, MuzzleDownMetres: 0.12f,
            FlashSizeMetres: 0.90f, SparkCount: 44u, SpreadDegrees: 10f, PlumeLobes: 1, IndoorHeatJoules: 18_200f),

        new(WeaponCatalog.KentuckyRifleId, PowderIgnitionKind.Flintlock,
            PanGrams: 0.50f, PanDelaySeconds: PanDelayStandard, BarrelGrams: 8.0f,
            MuzzleForwardMetres: 1.42f, MuzzleRightMetres: 0.17f, MuzzleDownMetres: 0.11f,
            FlashSizeMetres: 0.82f, SparkCount: 36u, SpreadDegrees: 7f, PlumeLobes: 1, IndoorHeatJoules: 15_300f),

        // --- Percussion pistols & pocket arms (crisp single shot per pull) ---
        new(WeaponCatalog.PocketDerringerId, PowderIgnitionKind.Percussion,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 2.8f,
            MuzzleForwardMetres: 0.56f, MuzzleRightMetres: 0.14f, MuzzleDownMetres: 0.09f,
            FlashSizeMetres: 0.38f, SparkCount: 18u, SpreadDegrees: 16f, PlumeLobes: 1, IndoorHeatJoules: 5_000f),

        new(WeaponCatalog.PercussionPistolId, PowderIgnitionKind.Percussion,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 4.8f,
            MuzzleForwardMetres: 0.70f, MuzzleRightMetres: 0.16f, MuzzleDownMetres: 0.10f,
            FlashSizeMetres: 0.52f, SparkCount: 24u, SpreadDegrees: 13f, PlumeLobes: 1, IndoorHeatJoules: 8_600f),

        // --- Revolvers & pepperbox (crisp single shot per pull) ---
        new(WeaponCatalog.PepperboxRevolverId, PowderIgnitionKind.Pepperbox,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 3.6f,
            MuzzleForwardMetres: 0.60f, MuzzleRightMetres: 0.15f, MuzzleDownMetres: 0.10f,
            FlashSizeMetres: 0.44f, SparkCount: 24u, SpreadDegrees: 18f, PlumeLobes: 1, IndoorHeatJoules: 6_500f),

        new(WeaponCatalog.PercussionRevolverId, PowderIgnitionKind.Revolver,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 4.0f,
            MuzzleForwardMetres: 0.72f, MuzzleRightMetres: 0.15f, MuzzleDownMetres: 0.10f,
            FlashSizeMetres: 0.48f, SparkCount: 24u, SpreadDegrees: 12f, PlumeLobes: 1, IndoorHeatJoules: 7_200f),

        new(WeaponCatalog.DragoonRevolverId, PowderIgnitionKind.Revolver,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 5.5f,
            MuzzleForwardMetres: 0.80f, MuzzleRightMetres: 0.16f, MuzzleDownMetres: 0.10f,
            FlashSizeMetres: 0.58f, SparkCount: 28u, SpreadDegrees: 12f, PlumeLobes: 1, IndoorHeatJoules: 9_900f),

        new(WeaponCatalog.RevolvingRifleId, PowderIgnitionKind.Revolver,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 7.6f,
            MuzzleForwardMetres: 1.16f, MuzzleRightMetres: 0.17f, MuzzleDownMetres: 0.11f,
            FlashSizeMetres: 0.78f, SparkCount: 36u, SpreadDegrees: 11f, PlumeLobes: 1, IndoorHeatJoules: 13_700f),

        // --- Percussion rifles, rifled muskets, and carbines ---
        new(WeaponCatalog.CavalryCarbineId, PowderIgnitionKind.Percussion,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 6.8f,
            MuzzleForwardMetres: 1.04f, MuzzleRightMetres: 0.17f, MuzzleDownMetres: 0.11f,
            FlashSizeMetres: 0.74f, SparkCount: 34u, SpreadDegrees: 11f, PlumeLobes: 1, IndoorHeatJoules: 12_200f),

        new(WeaponCatalog.BreechCarbineId, PowderIgnitionKind.Percussion,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 7.2f,
            MuzzleForwardMetres: 1.08f, MuzzleRightMetres: 0.17f, MuzzleDownMetres: 0.11f,
            FlashSizeMetres: 0.76f, SparkCount: 34u, SpreadDegrees: 10f, PlumeLobes: 1, IndoorHeatJoules: 13_000f),

        new(WeaponCatalog.PercussionRifleId, PowderIgnitionKind.Percussion,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 8.5f,
            MuzzleForwardMetres: 1.24f, MuzzleRightMetres: 0.18f, MuzzleDownMetres: 0.12f,
            FlashSizeMetres: 0.85f, SparkCount: 38u, SpreadDegrees: 8f, PlumeLobes: 1, IndoorHeatJoules: 15_300f),

        new(WeaponCatalog.MilitaryRifleId, PowderIgnitionKind.Percussion,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 8.8f,
            MuzzleForwardMetres: 1.22f, MuzzleRightMetres: 0.18f, MuzzleDownMetres: 0.12f,
            FlashSizeMetres: 0.86f, SparkCount: 40u, SpreadDegrees: 8f, PlumeLobes: 1, IndoorHeatJoules: 15_800f),

        new(WeaponCatalog.RifledMusketId, PowderIgnitionKind.Percussion,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 9.2f,
            MuzzleForwardMetres: 1.30f, MuzzleRightMetres: 0.18f, MuzzleDownMetres: 0.12f,
            FlashSizeMetres: 0.88f, SparkCount: 42u, SpreadDegrees: 8f, PlumeLobes: 1, IndoorHeatJoules: 16_600f),

        // --- Broad-plume scatter arms (blunderbuss, fowler, coach gun) ---
        new(WeaponCatalog.BrassBlunderbussId, PowderIgnitionKind.Scatter,
            PanGrams: 0.60f, PanDelaySeconds: PanDelayMusket, BarrelGrams: 13.5f,
            MuzzleForwardMetres: 0.98f, MuzzleRightMetres: 0.18f, MuzzleDownMetres: 0.12f,
            FlashSizeMetres: 1.15f, SparkCount: 64u, SpreadDegrees: 24f, PlumeLobes: 3, IndoorHeatJoules: 25_400f),

        new(WeaponCatalog.DoubleBarrelFowlerId, PowderIgnitionKind.Scatter,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 11.5f,
            MuzzleForwardMetres: 1.24f, MuzzleRightMetres: 0.18f, MuzzleDownMetres: 0.12f,
            FlashSizeMetres: 1.02f, SparkCount: 52u, SpreadDegrees: 18f, PlumeLobes: 2, IndoorHeatJoules: 20_700f),

        new(WeaponCatalog.CoachGunId, PowderIgnitionKind.Scatter,
            PanGrams: 0f, PanDelaySeconds: 0f, BarrelGrams: 12.5f,
            MuzzleForwardMetres: 0.96f, MuzzleRightMetres: 0.18f, MuzzleDownMetres: 0.12f,
            FlashSizeMetres: 1.08f, SparkCount: 58u, SpreadDegrees: 22f, PlumeLobes: 3, IndoorHeatJoules: 22_500f),
    ];

    private static readonly Dictionary<string, PowderWeaponSpec> ById =
        All.ToDictionary(spec => spec.WeaponId, StringComparer.OrdinalIgnoreCase);

    internal static bool TryGet(string? weaponId, out PowderWeaponSpec spec)
    {
        if (string.IsNullOrWhiteSpace(weaponId))
        {
            spec = null!;
            return false;
        }

        return ById.TryGetValue(weaponId, out spec!);
    }

    internal static PowderWeaponSpec DefaultMusket => ById[WeaponCatalog.FlintlockMusketId];
}
