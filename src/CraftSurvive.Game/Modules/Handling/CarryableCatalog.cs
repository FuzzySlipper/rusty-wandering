using System.Numerics;
using CraftSurvive.Game.Modules.Things;
using RustyWorlds.Actors;
using RustyWorlds.Handling;

namespace CraftSurvive.Game.Modules.Handling;

/// <summary>
/// Typed physical and interaction profile for one carryable loose frontier object kind (#13267).
/// </summary>
internal readonly record struct CarryableProfile(
    WorldContainerKind Kind,
    string DisplayName,
    Vector3 HalfExtents,
    float BaseMassKg,
    Hands BaseHands,
    float HoldDistanceMetres,
    bool CanHoldItems,
    bool TakesIn,
    bool GoesWhenEmpty,
    bool CarryablePrimary,
    float MassPerLoadUnitKg = CarryableCatalog.DefaultMassPerLoadUnitKg)
{
    /// <summary>Full box dimensions (2 × half-extents) in metres.</summary>
    internal Vector3 Size => HalfExtents * 2f;
}

/// <summary>
/// Named tuning and physical profiles for Wandering's loose carryable frontier objects
/// (crates, camp supplies, kegs, loose ground bundles, small parcels, and heavy iron-bound crates, #13267).
/// </summary>
internal static class CarryableCatalog
{
    /// <summary>Maximum mass in kilograms the player can lift; heavier objects are refused cleanly.</summary>
    internal const float MaxLiftMassKg = 32f;

    /// <summary>Maximum total mass in kilograms for single-hand lifting; heavier bundles upgrade to both hands.</summary>
    internal const float SingleHandMaxMassKg = 8f;

    /// <summary>Extra kilograms added per carry-load unit of items stored inside a carryable container.</summary>
    internal const float DefaultMassPerLoadUnitKg = 0.35f;

    /// <summary>Throw impulse per kilogram of object mass before capping by <see cref="MaxThrowImpulseNs"/>.</summary>
    internal const float ThrowImpulsePerKg = 8.5f;

    /// <summary>Maximum throw impulse in N·s so heavier objects throw shorter and slower.</summary>
    internal const float MaxThrowImpulseNs = 96f;

    /// <summary>Maximum launch speed on throw in m/s.</summary>
    internal const float MaxThrowSpeedMps = 14f;

    /// <summary>Upward launch lift added to thrown objects in m/s.</summary>
    internal const float ThrowLiftMps = 1.1f;

    /// <summary>Carrier capsule radius kept clear when placing or releasing loose objects (metres).</summary>
    internal const float CarrierBodyRadiusMetres = 0.35f;

    /// <summary>Minimum closing speed (m/s) before a thrown or falling loose object deals an actor blow.</summary>
    internal const float MinBlowSpeedMps = 2.5f;

    /// <summary>Minimum solver momentum/impulse (N·s) before an actor impact deals harm.</summary>
    internal const float MinBlowImpulseNs = 8.0f;

    /// <summary>Damage points per N·s of impact momentum (mass × speed), clamped to [<see cref="MinBlowDamage"/>, <see cref="MaxBlowDamage"/>].</summary>
    internal const double BlowDamagePerMomentum = 0.25d;

    /// <summary>Minimum blow damage dealt by a significant thrown/falling hit.</summary>
    internal const double MinBlowDamage = 3.0d;

    /// <summary>Maximum blow damage dealt by a single heavy thrown/falling object impact.</summary>
    internal const double MaxBlowDamage = 35.0d;

    /// <summary>Standard refusal shown when an object exceeds <see cref="MaxLiftMassKg"/>.</summary>
    internal const string TooHeavyMessage = "It is too heavy to lift.";

    /// <summary>Blow cause attributed when an airborne thrown object strikes an actor.</summary>
    internal const string ThrownObjectBlowCause = "thrown object";

    /// <summary>Blow cause attributed when a falling loose object strikes an actor.</summary>
    internal const string FallingObjectBlowCause = "falling object";

    /// <summary>Default physics, reach, settling, and impact tuning shared by <see cref="WanderingCarrying"/>.</summary>
    internal static CarryTuning DefaultTuning { get; } = new CarryTuning
    {
        Reach = 2.8f,
        PlaceReach = 3.0f,
        HoldDistance = 1.25f,
        HoldDrop = 0.28f,
        ActivationRadius = 28f,
        RetireMargin = 4f,
        MaxFallBelowRest = 36f,
    }.Validate();

    private static readonly Dictionary<WorldContainerKind, CarryableProfile> Profiles = new()
    {
        [WorldContainerKind.GroundBag] = new CarryableProfile(
            WorldContainerKind.GroundBag,
            DisplayName: "Ground bag",
            HalfExtents: WorldThingsPresenter.BagSize * 0.5f,
            BaseMassKg: 2.0f,
            BaseHands: Hands.None,
            HoldDistanceMetres: 1.15f,
            CanHoldItems: true,
            TakesIn: false,
            GoesWhenEmpty: true,
            CarryablePrimary: false),
        [WorldContainerKind.SupplyCrate] = new CarryableProfile(
            WorldContainerKind.SupplyCrate,
            DisplayName: "Supply crate",
            HalfExtents: new Vector3(0.26f, 0.24f, 0.26f),
            BaseMassKg: 8.0f,
            BaseHands: Hands.Both,
            HoldDistanceMetres: 1.25f,
            CanHoldItems: true,
            TakesIn: true,
            GoesWhenEmpty: false,
            CarryablePrimary: true),
        [WorldContainerKind.CampSupplies] = new CarryableProfile(
            WorldContainerKind.CampSupplies,
            DisplayName: "Camp supplies",
            HalfExtents: new Vector3(0.24f, 0.20f, 0.24f),
            BaseMassKg: 5.0f,
            BaseHands: Hands.Both,
            HoldDistanceMetres: 1.20f,
            CanHoldItems: true,
            TakesIn: true,
            GoesWhenEmpty: false,
            CarryablePrimary: true),
        [WorldContainerKind.Keg] = new CarryableProfile(
            WorldContainerKind.Keg,
            DisplayName: "Keg",
            HalfExtents: new Vector3(0.22f, 0.28f, 0.22f),
            BaseMassKg: 9.0f,
            BaseHands: Hands.Both,
            HoldDistanceMetres: 1.22f,
            CanHoldItems: true,
            TakesIn: false,
            GoesWhenEmpty: false,
            CarryablePrimary: true),
        [WorldContainerKind.HeavyCrate] = new CarryableProfile(
            WorldContainerKind.HeavyCrate,
            DisplayName: "Iron-bound crate",
            HalfExtents: new Vector3(0.34f, 0.30f, 0.34f),
            BaseMassKg: 65.0f,
            BaseHands: Hands.Both,
            HoldDistanceMetres: 1.35f,
            CanHoldItems: false,
            TakesIn: false,
            GoesWhenEmpty: false,
            CarryablePrimary: true,
            MassPerLoadUnitKg: 0f),
        [WorldContainerKind.SmallParcel] = new CarryableProfile(
            WorldContainerKind.SmallParcel,
            DisplayName: "Parcel",
            HalfExtents: new Vector3(0.14f, 0.15f, 0.14f),
            BaseMassKg: 1.8f,
            BaseHands: Hands.None,
            HoldDistanceMetres: 1.10f,
            CanHoldItems: true,
            TakesIn: false,
            GoesWhenEmpty: false,
            CarryablePrimary: true),
    };

    /// <summary>Fallback physical specification for unknown or retired loose object ids.</summary>
    internal static CarrySpec DefaultFallbackSpec { get; } = new(
        HalfExtents: new Vector3(0.22f, 0.20f, 0.22f),
        Mass: 4.0f,
        TakesHands: Hands.Both,
        KeepUpright: false,
        HoldDistance: 1.20f);

    /// <summary>True when <paramref name="kind"/> is a loose physical object managed by <see cref="WanderingCarrying"/>.</summary>
    internal static bool IsCarryable(WorldContainerKind kind) => Profiles.ContainsKey(kind);

    /// <summary>Looks up the typed physical profile for <paramref name="kind"/>.</summary>
    internal static bool TryGetProfile(WorldContainerKind kind, out CarryableProfile profile) =>
        Profiles.TryGetValue(kind, out profile);

    /// <summary>Returns the typed profile for <paramref name="kind"/>, throwing if <paramref name="kind"/> is not carryable.</summary>
    internal static CarryableProfile ProfileOf(WorldContainerKind kind) =>
        Profiles.TryGetValue(kind, out CarryableProfile profile)
            ? profile
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, "Container kind is not a carryable loose object.");

    /// <summary>Computes the live <see cref="CarrySpec"/> for <paramref name="kind"/> including its current contents load.</summary>
    internal static CarrySpec ComputeSpec(WorldContainerKind kind, ulong contentsLoadUnits)
    {
        if (!Profiles.TryGetValue(kind, out CarryableProfile profile))
            return DefaultFallbackSpec;

        float mass = profile.BaseMassKg + (contentsLoadUnits * profile.MassPerLoadUnitKg);
        Hands takesHands = profile.BaseHands == Hands.None && mass > SingleHandMaxMassKg
            ? Hands.Both
            : profile.BaseHands;
        return new CarrySpec(
            HalfExtents: profile.HalfExtents,
            Mass: mass,
            TakesHands: takesHands,
            KeepUpright: false,
            HoldDistance: profile.HoldDistanceMetres);
    }

    /// <summary>Parses a friendly token (used by <c>craft.things.spawn</c>) into a carryable <see cref="WorldContainerKind"/>.</summary>
    internal static bool TryParseSpawnKind(string? token, out WorldContainerKind kind)
    {
        switch ((token ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "crate" or "supply-crate" or "supplycrate":
                kind = WorldContainerKind.SupplyCrate;
                return true;
            case "supplies" or "camp-supplies" or "campsupplies" or "camp":
                kind = WorldContainerKind.CampSupplies;
                return true;
            case "keg" or "cask" or "barrel":
                kind = WorldContainerKind.Keg;
                return true;
            case "heavy" or "heavy-crate" or "heavycrate" or "iron-crate":
                kind = WorldContainerKind.HeavyCrate;
                return true;
            case "parcel" or "small-parcel" or "smallparcel" or "bundle":
                kind = WorldContainerKind.SmallParcel;
                return true;
            case "bag" or "ground-bag" or "groundbag":
                kind = WorldContainerKind.GroundBag;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
