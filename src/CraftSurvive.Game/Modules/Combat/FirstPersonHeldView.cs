using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.FirstPerson;
using RustyWorlds.Actors;
using RustyWorlds.Holding;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>
/// First-person viewmodel presentation for Wandering Years: headless 57-joint Parahuman arms driven by
/// Engine <see cref="FirstPersonArms"/> (playing baked UAL sword idle and attack clips from
/// <c>content/game/held/parahuman-traveler.glb</c>), plus crafted 3D melee weapon meshes riding the
/// right hand grip on <see cref="RenderLayer.Viewmodel"/> with walk sway, impact recoil punch, and smooth swap dip.
/// </summary>
internal sealed class FirstPersonHeldView : IDisposable
{
    private const string RigPath = "held/parahuman-traveler.rig.json";
    private const string SabreGlbPath = "held/cavalry_sabre_1840.glb";
    private const string CutlassGlbPath = "held/naval_cutlass_1841.glb";
    private const string SpadroonGlbPath = "held/officer_spadroon.glb";
    private const string SwordBayonetGlbPath = "held/sword_bayonet.glb";
    private const string SocketBayonetGlbPath = "held/socket_bayonet.glb";
    private const string BowieGlbPath = "held/bowie_knife.glb";
    private const string DirkGlbPath = "held/sailors_dirk.glb";
    private const string HatchetGlbPath = "held/camp_hatchet.glb";
    private const string FellingAxeGlbPath = "held/felling_axe.glb";
    private const string BillhookGlbPath = "held/woodsman_billhook.glb";
    private const string PickaxeGlbPath = "held/miners_pickaxe.glb";
    private const string RockPickGlbPath = "held/geologists_rock_pick.glb";
    private const string BlacksmithHammerGlbPath = "held/blacksmith_hammer.glb";
    private const string HandsawGlbPath = "held/carpenters_handsaw.glb";
    private const string AlpenstockGlbPath = "held/alpenstock.glb";
    private const string CrowbarGlbPath = "held/iron_crowbar.glb";
    private const string MattockGlbPath = "held/trench_mattock.glb";
    private const string SpadeGlbPath = "held/trench_spade.glb";
    private const string WoodMaulGlbPath = "held/wood_maul.glb";
    private const string HarbourGaffGlbPath = "held/harbour_gaff.glb";
    private const string FlintlockPistolGlbPath = "held/flintlock_pistol.glb";
    private const string PercussionPistolGlbPath = "held/percussion_pistol.glb";
    private const string PercussionRifleGlbPath = "held/percussion_rifle.glb";
    private const string FlintlockMusketGlbPath = "held/flintlock_musket.glb";
    private const string RifledMusketGlbPath = "held/rifled_musket.glb";
    private const string MilitaryRifleGlbPath = "held/military_rifle.glb";
    private const string BrassBlunderbussGlbPath = "held/brass_blunderbuss.glb";
    private const string CavalryCarbineGlbPath = "held/cavalry_carbine.glb";
    private const string DoubleBarrelFowlerGlbPath = "held/double_barrel_fowler.glb";
    private const string KentuckyRifleGlbPath = "held/kentucky_rifle.glb";
    private const string PercussionRevolverGlbPath = "held/percussion_revolver.glb";
    private const string DragoonRevolverGlbPath = "held/dragoon_revolver.glb";
    private const string DragoonShoulderStockGlbPath = "held/dragoon_shoulder_stock.glb";
    private const string PepperboxRevolverGlbPath = "held/pepperbox_revolver.glb";
    private const string PocketDerringerGlbPath = "held/pocket_derringer.glb";
    private const string CoachGunGlbPath = "held/coach_gun.glb";
    private const string BreechCarbineGlbPath = "held/breech_carbine.glb";
    private const string DuelingPistolGlbPath = "held/dueling_pistol.glb";
    private const string RevolvingRifleGlbPath = "held/revolving_rifle.glb";
    private const string BayonetJointName = "bone_bayonet";
    private const string StockJointName = "bone_stock";
    private const string SpearGlbPath = "held/boar_spear.glb";
    private const string LanternGlbPath = "held/bullseye_lantern.glb";
    private const string PitchTorchGlbPath = "held/pitch_torch.glb";
    private const string SpyglassGlbPath = "held/brass_spyglass.glb";
    private const string CompassGlbPath = "held/pocket_compass.glb";
    private const string OilFlaskGlbPath = "held/brass_oil_flask.glb";
    private const string PowderHornGlbPath = "held/powder_horn.glb";
    private const string PowderFlaskGlbPath = "held/powder_flask.glb";
    private const string CapPouchGlbPath = "held/cap_pouch.glb";
    private const string BulletMoldGlbPath = "held/bullet_mold.glb";
    private const string CartridgeBoxGlbPath = "held/cartridge_box.glb";
    private const string TinCanteenGlbPath = "held/tin_canteen.glb";
    private const string TinderboxGlbPath = "held/tinderbox.glb";
    private const string PocketWatchGlbPath = "held/pocket_watch.glb";
    private const string MapCaseGlbPath = "held/map_case.glb";
    private const string FishingCreelGlbPath = "held/fishing_creel.glb";
    private const string ApothecaryBottleGlbPath = "held/apothecary_bottle.glb";
    private const string MedicalRollGlbPath = "held/medical_roll.glb";
    private const string TinCoffeePotGlbPath = "held/tin_coffee_pot.glb";
    private const string RationPackGlbPath = "held/ration_pack.glb";
    private const string StraightRazorGlbPath = "held/straight_razor.glb";
    private const float SwapDropMetres = 0.16f;
    private const float SwapPitchDegrees = -14f;
    private const float HolsterDropMetres = 0.58f;
    private const float HolsterPitchDegrees = -42f;
    private const float OffHandYieldDropMetres = 0.42f;
    private const float OffHandYieldPitchDegrees = -36f;
    private const float RegripRollDegrees = 7.5f;
    private const float RecoilDurationSeconds = 0.16f;
    private const float LandingDurationSeconds = 0.22f;
    private const string MeleeEquipClipName = "FPS_Melee_Equip";
    private const string FirearmEquipClipName = "FPS_Firearm_Equip";

    // Framing carry tuned to the 57-joint MPFB2 first-person Parahuman rig (wy-traveler villager recipe):
    // keeps crosshair clear while framing the right forearm sleeve cuff, closed fist, and weapon silhouette cleanly.
    private static readonly Vector3 ClipCarry = new(0.032f, -0.012f, 0.012f);
    // Raised melee/unarmed guard posture blended by shared RustyWorlds Guard.Height (#13109).
    private static readonly Vector3 GuardRaiseCarry = new(-0.08f, 0.06f, -0.05f);
    private static readonly Vector3 GuardRaiseTurn = new(14f, 26f, 34f);
    // Firearm presentation offsets bring 19th-century stocks, lockplates, flintlock cocks, and hammers
    // prominently into view with minimal arm dominance: STALKER/Silverballer lower-right at rest and
    // Red Orchestra cheek-weld in rifle ADS (paired with spine.bend -26..-30 in the baked poses so the
    // torso/collar stay safely behind the camera). An aimed pistol is posed at arm's length and carried back
    // toward the eye. Keep authoring/motion/fps-context.json's clipOffsets equal to ClipCarry plus these.
    private static readonly Vector3 RifleIdleCarryOffset = new(0.052f, -0.030f, 0.072f);
    private static readonly Vector3 RifleAdsCarryOffset = new(-0.219f, -0.028f, 0.114f);
    private static readonly Vector3 PistolIdleCarryOffset = new(0.056f, 0.154f, 0.288f);
    private static readonly Vector3 PistolAdsCarryOffset = new(-0.064f, 0.061f, 0.108f);
    // A gun at the hip points loosely ahead with its muzzle low, never at the crosshair: the shot is a raycast, and a
    // level barrel hides the gun's side behind a line to the middle of the screen. Its clips are baked level, so the
    // arms tilt about the shoulder until the gun is aimed. The same tilt is in authoring/motion/fps-context.json's clipTilts.
    private const float HipGunPitchDegrees = -12f;
    // An aimed pistol is drawn through a narrower view, so its sights are large and the arm falls below the frame.
    // Keep it equal to fovDeg in authoring/motion/fps-context-pistol-aim.json.
    private const float PistolAdsFieldOfViewDegrees = 45f;
    // Ready and aimed holds are still poses, played at one time. A looped one starts its fade again each time round, so
    // the arms never reach it and a gun's sights stay off the centre.
    private const float HoldTime = 0f;
    private static readonly Vector3 ShoulderRest = new(0.1789f, -0.2547f, 0.1031f);
    private static readonly Vector3 ElbowPole = new(0.76f, -0.40f, -0.02f);
    private static readonly Vector3 DefaultHold = new(0f, -90f, 12f);
    private static readonly Vector3 OffHandRestGrip = new(-0.30f, -0.70f, -0.15f);
    private static readonly Vector3 OffHandUtilityGrip = new(-0.24f, -0.22f, -0.44f);
    private static readonly Vector3 OffHandLanternOffset = new(0.026f, -0.010f, -0.026f);
    private static readonly Vector3 OffHandTorchOffset = new(0.014f, -0.024f, -0.018f);
    private static readonly Vector3 OffHandSpyglassOffset = new(0.016f, 0.008f, -0.024f);
    private static readonly Vector3 OffHandCompassOffset = new(0.032f, 0.056f, -0.012f);
    private static readonly Vector3 OffHandOilFlaskOffset = new(0.024f, 0.014f, -0.016f);
    private static readonly Vector3 OffHandPowderHornOffset = new(0.030f, 0.024f, -0.024f);
    private static readonly Vector3 OffHandPowderFlaskOffset = new(0.024f, 0.018f, -0.018f);
    private static readonly Vector3 OffHandCapPouchOffset = new(0.026f, 0.028f, -0.014f);
    private static readonly Vector3 OffHandBulletMoldOffset = new(0.026f, 0.032f, -0.022f);
    private static readonly Vector3 OffHandCartridgeBoxOffset = new(0.032f, 0.024f, -0.020f);
    private static readonly Vector3 OffHandTinCanteenOffset = new(0.028f, 0.020f, -0.018f);
    private static readonly Vector3 OffHandTinderboxOffset = new(0.030f, 0.044f, -0.012f);
    private static readonly Vector3 OffHandPocketWatchOffset = new(0.032f, 0.048f, -0.010f);
    private static readonly Vector3 OffHandMapCaseOffset = new(0.024f, 0.018f, -0.022f);
    private static readonly Vector3 OffHandFishingCreelOffset = new(0.036f, 0.012f, -0.024f);
    private static readonly Vector3 OffHandApothecaryBottleOffset = new(0.024f, 0.024f, -0.014f);
    private static readonly Vector3 OffHandMedicalRollOffset = new(0.032f, 0.028f, -0.016f);
    private static readonly Vector3 OffHandTinCoffeePotOffset = new(0.036f, 0.012f, -0.026f);
    private static readonly Vector3 OffHandRationPackOffset = new(0.032f, 0.022f, -0.018f);
    private static readonly Vector3 OffHandStraightRazorOffset = new(0.024f, 0.038f, -0.018f);
    private static readonly Vector3 OffHandUtilityHold = new(-84f, 0f, 16f);

    /// <summary>Off-hand shaft grip placement (in main-hand Look space) when no off-hand utility is equipped.</summary>
    private readonly record struct TwoHandOffGrip(
        Vector3 ShaftOffset,
        Vector3 OffHandHold,
        float Close);

    /// <summary>Where a weapon sits in the hand at its first-person size, and the name its own arm clips carry.</summary>
    private readonly record struct HeldSocket(string HandBone, Transform LocalTransform, string Weapon);

    /// <summary>Per-archetype clip pairing, canonical palm hold orientation (degrees in HandFrame), and optional two-hand/ADS support.</summary>
    private readonly record struct MeleeAnimProfile(
        string IdleClip,
        ArmClip AttackClip,
        Vector3 HandHold,
        bool UsesClipLeftHand = false,
        TwoHandOffGrip? TwoHand = null,
        string? ReloadClip = null,
        float ReloadSeconds = 0f,
        bool UsesClipLeftHandOnReload = false,
        string EquipClip = MeleeEquipClipName,
        string? AdsIdleClip = null,
        ArmClip? AdsAttackClip = null,
        float AdsTransitionSeconds = 0.30f,
        Vector3 IdleCarryOffset = default,
        Vector3 AdsCarryOffset = default,
        float IdlePitchDegrees = 0f,
        float AdsFieldOfViewDegrees = 0f);

    private static readonly TwoHandOffGrip HeavyToolTwoHand = new(
        // Left hand grips the lower haft (+0.20m toward butt) in lower-center-left while right hand grips higher up;
        // keeps both sleeves cleanly on their own sides of the viewport with zero lens crossing.
        ShaftOffset: new Vector3(0f, 0f, +0.20f),
        OffHandHold: new Vector3(0f, 90f, -12f),
        Close: 0.35f);

    private static readonly TwoHandOffGrip PolearmTwoHand = new(
        // Left guide hand cradles the ash shaft 20cm ahead toward the iron boar-spear socket, keeping both sleek sleeves side-by-side.
        ShaftOffset: new Vector3(0f, 0f, -0.20f),
        OffHandHold: new Vector3(28f, 90f, -24f),
        Close: 0.35f);

    private static readonly TwoHandOffGrip LongarmForendTwoHand = new(
        // Cupped left palm seated directly beneath the wooden forend (+0.084 right, -0.024 down, -0.26m ahead of right wrist)
        // with thumb along the left flank and fingers curled snugly up the right side of the forend.
        ShaftOffset: new Vector3(0.084f, -0.024f, -0.26f),
        OffHandHold: new Vector3(44f, 90f, -20f),
        Close: 0.85f);

    private static readonly TwoHandOffGrip StockedRevolverTwoHand = new(
        // Compact left support seated directly beneath the barrel/loading-lever frame of a shoulder-stocked 1848 Dragoon revolver.
        ShaftOffset: new Vector3(0.078f, -0.028f, -0.17f),
        OffHandHold: new Vector3(44f, 90f, -20f),
        Close: 0.85f);

    private static readonly MeleeAnimProfile SwordProfile = new(
        IdleClip: "FPS_Sword_Idle",
        AttackClip: new ArmClip("FPS_Sword_Slash", new ClipMarks(Start: 0f, Strike: 0.259f, Recover: 0.414f, End: 1.0f)) { Fade = 0.06f },
        HandHold: new Vector3(0f, -90f, 26f));

    private static readonly MeleeAnimProfile KnifeProfile = new(
        IdleClip: "FPS_Knife_Idle",
        AttackClip: new ArmClip("FPS_Knife_Slash", new ClipMarks(Start: 0f, Strike: 0.271f, Recover: 0.438f, End: 1.0f)) { Fade = 0.05f },
        HandHold: new Vector3(0f, -90f, 20f));

    private static readonly MeleeAnimProfile HatchetProfile = new(
        IdleClip: "FPS_Hatchet_Idle",
        AttackClip: new ArmClip("FPS_Hatchet_Chop", new ClipMarks(Start: 0f, Strike: 0.290f, Recover: 0.452f, End: 1.0f)) { Fade = 0.06f },
        HandHold: new Vector3(0f, -90f, 14f));

    private static readonly MeleeAnimProfile TwoHandAxeProfile = new(
        IdleClip: "FPS_Pickaxe_Idle",
        AttackClip: new ArmClip("FPS_Pickaxe_Swing", new ClipMarks(Start: 0f, Strike: 0.321f, Recover: 0.487f, End: 1.0f)) { Fade = 0.07f },
        HandHold: new Vector3(0f, -76f, 14f),
        TwoHand: HeavyToolTwoHand);

    private static readonly MeleeAnimProfile PickaxeProfile = new(
        IdleClip: "FPS_Pickaxe_Idle",
        AttackClip: new ArmClip("FPS_Pickaxe_Swing", new ClipMarks(Start: 0f, Strike: 0.321f, Recover: 0.487f, End: 1.0f)) { Fade = 0.07f },
        HandHold: new Vector3(0f, -76f, 16f),
        TwoHand: HeavyToolTwoHand);

    private static readonly MeleeAnimProfile SpearProfile = new(
        IdleClip: "FPS_Spear_Idle",
        AttackClip: new ArmClip("FPS_Spear_Thrust", new ClipMarks(Start: 0f, Strike: 0.355f, Recover: 0.613f, End: 1.0f)) { Fade = 0.06f },
        HandHold: new Vector3(0f, -104f, 50f),
        TwoHand: PolearmTwoHand);

    private static readonly MeleeAnimProfile FistsProfile = new(
        IdleClip: "FPS_Fists_Idle",
        AttackClip: new ArmClip("FPS_Fists_Punch", new ClipMarks(Start: 0f, Strike: 0.333f, Recover: 0.583f, End: 1.0f)) { Fade = 0.06f },
        HandHold: DefaultHold,
        UsesClipLeftHand: true);

    private static readonly MeleeAnimProfile PistolProfile = new(
        IdleClip: "FPS_Pistol_Idle",
        AttackClip: new ArmClip("FPS_Pistol_Fire", new ClipMarks(Start: 0f, Strike: 0.125f, Recover: 0.500f, End: 1.0f)) { Fade = 0.05f },
        HandHold: new Vector3(0f, 90f, -96f),
        ReloadClip: "FPS_Pistol_Reload",
        ReloadSeconds: 1.80f,
        UsesClipLeftHandOnReload: true,
        // The long guns' draw is posed on a shouldered gun; the swap's own rise raises a pistol.
        EquipClip: "FPS_Pistol_Idle",
        AdsIdleClip: "FPS_Pistol_Ads",
        AdsAttackClip: new ArmClip("FPS_Pistol_Ads_Fire", new ClipMarks(Start: 0f, Strike: 0.125f, Recover: 0.500f, End: 1.0f)) { Fade = 0.05f },
        AdsTransitionSeconds: 0.24f,
        IdleCarryOffset: PistolIdleCarryOffset,
        IdlePitchDegrees: HipGunPitchDegrees,
        AdsCarryOffset: PistolAdsCarryOffset,
        AdsFieldOfViewDegrees: PistolAdsFieldOfViewDegrees);

    private static readonly MeleeAnimProfile RifleProfile = new(
        IdleClip: "FPS_Rifle_Idle",
        AttackClip: new ArmClip("FPS_Rifle_Fire", new ClipMarks(Start: 0f, Strike: 0.121f, Recover: 0.483f, End: 1.0f)) { Fade = 0.05f },
        HandHold: new Vector3(0f, 90f, -92f),
        TwoHand: LongarmForendTwoHand,
        ReloadClip: "FPS_Rifle_Reload",
        ReloadSeconds: 2.10f,
        EquipClip: FirearmEquipClipName,
        AdsIdleClip: "FPS_Rifle_Ads",
        AdsAttackClip: new ArmClip("FPS_Rifle_Ads_Fire", new ClipMarks(Start: 0f, Strike: 0.121f, Recover: 0.483f, End: 1.0f)) { Fade = 0.05f },
        AdsTransitionSeconds: 0.34f,
        IdleCarryOffset: RifleIdleCarryOffset,
        IdlePitchDegrees: HipGunPitchDegrees,
        AdsCarryOffset: RifleAdsCarryOffset);

    private static readonly MeleeAnimProfile StockedRevolverProfile = new(
        IdleClip: "FPS_Rifle_Idle",
        AttackClip: new ArmClip("FPS_Rifle_Fire", new ClipMarks(Start: 0f, Strike: 0.121f, Recover: 0.483f, End: 1.0f)) { Fade = 0.05f },
        HandHold: new Vector3(0f, 90f, -94f),
        TwoHand: StockedRevolverTwoHand,
        ReloadClip: "FPS_Pistol_Reload",
        ReloadSeconds: 1.80f,
        UsesClipLeftHandOnReload: true,
        EquipClip: FirearmEquipClipName,
        AdsIdleClip: "FPS_Rifle_Ads",
        AdsAttackClip: new ArmClip("FPS_Rifle_Ads_Fire", new ClipMarks(Start: 0f, Strike: 0.121f, Recover: 0.483f, End: 1.0f)) { Fade = 0.05f },
        AdsTransitionSeconds: 0.30f,
        IdleCarryOffset: RifleIdleCarryOffset,
        IdlePitchDegrees: HipGunPitchDegrees,
        AdsCarryOffset: RifleAdsCarryOffset);

    private static readonly MeleeAnimProfile HeavyLongarmProfile = new(
        IdleClip: "FPS_Rifle_Idle",
        AttackClip: new ArmClip("FPS_HeavyLongarm_Fire", new ClipMarks(Start: 0f, Strike: 0.097f, Recover: 0.500f, End: 1.0f)) { Fade = 0.05f },
        HandHold: new Vector3(0f, 90f, -92f),
        TwoHand: LongarmForendTwoHand,
        ReloadClip: "FPS_Rifle_Reload",
        ReloadSeconds: 2.10f,
        EquipClip: FirearmEquipClipName,
        AdsIdleClip: "FPS_Rifle_Ads",
        AdsAttackClip: new ArmClip("FPS_HeavyLongarm_Ads_Fire", new ClipMarks(Start: 0f, Strike: 0.097f, Recover: 0.500f, End: 1.0f)) { Fade = 0.05f },
        AdsTransitionSeconds: 0.38f,
        IdleCarryOffset: RifleIdleCarryOffset,
        IdlePitchDegrees: HipGunPitchDegrees,
        AdsCarryOffset: RifleAdsCarryOffset);

    private MeleeAnimProfile ProfileForWeapon(string weaponId)
    {
        string key = (weaponId ?? string.Empty).ToLowerInvariant();
        if (string.Equals(key, WeaponCatalog.DragoonRevolverId, StringComparison.Ordinal) && shoulderStockAttached)
            return StockedRevolverProfile;

        return key switch
        {
            WeaponCatalog.FistsId => FistsProfile,
            WeaponCatalog.BowieId or WeaponCatalog.DirkId => KnifeProfile,
            WeaponCatalog.FellingAxeId => TwoHandAxeProfile,
            WeaponCatalog.HatchetId or WeaponCatalog.BillhookId
                or WeaponCatalog.RockPickId or WeaponCatalog.BlacksmithHammerId
                or WeaponCatalog.HandsawId or WeaponCatalog.CrowbarId => HatchetProfile,
            WeaponCatalog.PickaxeId or WeaponCatalog.MattockId or WeaponCatalog.SpadeId
                or WeaponCatalog.WoodMaulId => PickaxeProfile,
            WeaponCatalog.SpearId or WeaponCatalog.AlpenstockId or WeaponCatalog.HarbourGaffId => SpearProfile,
            WeaponCatalog.FlintlockPistolId or WeaponCatalog.PercussionPistolId or WeaponCatalog.DuelingPistolId
                or WeaponCatalog.PercussionRevolverId or WeaponCatalog.DragoonRevolverId
                or WeaponCatalog.PepperboxRevolverId or WeaponCatalog.PocketDerringerId => PistolProfile,
            WeaponCatalog.FlintlockMusketId or WeaponCatalog.RifledMusketId
                or WeaponCatalog.DoubleBarrelFowlerId or WeaponCatalog.CoachGunId
                or WeaponCatalog.BrassBlunderbussId => HeavyLongarmProfile,
            WeaponCatalog.MilitaryRifleId or WeaponCatalog.PercussionRifleId or WeaponCatalog.KentuckyRifleId
                or WeaponCatalog.CavalryCarbineId or WeaponCatalog.BreechCarbineId
                or WeaponCatalog.RevolvingRifleId => RifleProfile,
            _ => SwordProfile,
        };
    }

    // Long-hafted 2-hand tools place the right hand higher on the upper-middle haft so the left hand cleanly
    // grasps the lower haft (+0.20m toward butt) while polearms place the right hand rear and left hand forward (-0.20m).
    private static readonly Vector3 FellingAxeGripOffset = new(0f, 0f, -0.22f);
    private static readonly Vector3 PickaxeGripOffset = new(0f, 0f, -0.20f);
    private static readonly Vector3 BoarSpearGripOffset = new(0f, 0f, -0.18f);
    private static readonly Vector3 AlpenstockGripOffset = new(0f, 0f, -0.18f);
    private static readonly Vector3 CrowbarGripOffset = new(0f, 0f, -0.10f);
    private static readonly Vector3 MattockGripOffset = new(0f, 0f, -0.24f);
    private static readonly Vector3 SpadeGripOffset = new(0f, 0f, -0.24f);
    private static readonly Vector3 WoodMaulGripOffset = new(0f, 0f, -0.22f);
    private static readonly Vector3 HarbourGaffGripOffset = new(0f, 0f, -0.16f);
    // Fine local palm-pocket seating in Look space (-Z barrel, +Y top, +X right) so the trigger guard sits at the index finger.
    private static readonly Vector3 PistolAimOffset = new(0f, -0.018f, 0.012f);
    private static readonly Vector3 RifleAimOffset = new(0f, -0.012f, 0.010f);

    // Canonical sand3d held GLBs use +Y = business end, +Z = cutting edge / top of barrel, +X = right.
    // FirstPersonHeldView's palm hold expects -Z = business end, +Y = cutting edge / top of barrel, +X = right (-90° around X).
    private static readonly Quaternion CanonicalHeldTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI * 0.5f);
    // Bullseye lantern sits upright in the left hand with its convex lens aimed forward (-Z) and slightly inward for a 3/4 read.
    private static readonly Quaternion OffHandLanternTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI - 0.24f);
    // Iron-caged pitch torch tilts slightly forward & outward in the left hand to keep embers clear of the face.
    private static readonly Quaternion OffHandTorchTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.14f) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.08f));
    // Brass spyglass tilts forward-up & slightly inward in the left hand so leather grip, collars, and draw tubes read crisply.
    private static readonly Quaternion OffHandSpyglassTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.58f)
        * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.35f)
        * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.18f));
    // Open-lid surveyor's compass dial (+Z in canonical GLB) faces directly back toward the player's eye, tilted slightly into the palm.
    private static readonly Quaternion OffHandCompassTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.24f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.26f));
    // Hammered copper oil flask rests upright in the left palm turned 3/4 inward so the embossed medallion, leather belt, and brass spout read crisply.
    private static readonly Quaternion OffHandOilFlaskTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.42f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.10f));
    // Carved frontier powder horn sweeps cleanly across the left palm with its ivory arc, brass tacks, and banded spout facing 3/4 toward the camera.
    private static readonly Quaternion OffHandPowderHornTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.45f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.14f) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.18f));
    // Embossed copper percussion powder flask faces 3/4 toward the eye so the sculpted scallop-shell flutes and brass thumb-lever charger read crisply.
    private static readonly Quaternion OffHandPowderFlaskTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.42f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.10f));
    // Saddle-stitched leather cap pouch faces 3/4 inward so the scalloped flap, sheepskin fleece, and brass finial stud catch sunlight.
    private static readonly Quaternion OffHandCapPouchTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.48f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.16f));
    // Forged-iron scissor bullet mold tilts slightly back toward the viewer so the twin walnut handles, brass hinge, iron jaws, and sprue cutter read clearly.
    private static readonly Quaternion OffHandBulletMoldTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.40f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.26f) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.12f));
    // Blackened bridle-leather paper-cartridge box turns 3/4 inward so the domed oval brass medallion, stitched flap, and side D-rings shine cleanly.
    private static readonly Quaternion OffHandCartridgeBoxTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.46f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.14f));
    // Wool-covered tin drum canteen turns 3/4 toward the eye so the stitched wool cover, pewter rim, cork stopper, and brass tether chain read crisply.
    private static readonly Quaternion OffHandTinCanteenTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.44f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.10f));
    // Open oval brass pocket tinderbox tilts up toward the viewer so the open lid, forged C-shaped firesteel, and flint show cleanly inside the palm.
    private static readonly Quaternion OffHandTinderboxTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.30f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.22f));
    // Open-lid hunter pocket watch faces right back toward the player's eye so the porcelain dial, blued hands, and engraved hunter lid read crisply.
    private static readonly Quaternion OffHandPocketWatchTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.24f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.18f));
    // Cylindrical stitched saddle-leather map case tilts gently forward-inward so the roller buckle cinch strap, end caps, and brass D-rings read clearly.
    private static readonly Quaternion OffHandMapCaseTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.48f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.22f) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.16f));
    // Curved woven willow wicker fishing creel turns 3/4 inward so the basket weave, dark leather rim binding, and brass front buckle clasp read cleanly.
    private static readonly Quaternion OffHandFishingCreelTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.48f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.16f));
    // Octagonal amber-glass apothecary tincture bottle turns 3/4 inward so the glowing glass facets, crimson wax drips, neck twine bow, and parchment band shine.
    private static readonly Quaternion OffHandApothecaryBottleTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.38f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.08f));
    // Half-open saddle-leather field medical roll faces right toward the player so the linen bandage, twin corked vials, steel lancet, and brass buckle read crisply.
    private static readonly Quaternion OffHandMedicalRollTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.34f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.16f));
    // Soot-patinated pewter-tin camp coffee pot turns gently 3/4 so the gooseneck spout, domed brass-finial lid, and rear loop handle silhouette read clearly.
    private static readonly Quaternion OffHandTinCoffeePotTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.36f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.10f));
    // Folded waxed-canvas trail ration parcel tilts cleanly toward the eye showing its crisscross hemp twine, bow knot, and turned wooden toggle.
    private static readonly Quaternion OffHandRationPackTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.42f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.22f));
    // Opened Sheffield straight razor turns 3/4 across the left palm so the mottled horn scales, brass pivot, monkey-tail tang, and hollow-ground steel blade glint.
    private static readonly Quaternion OffHandStraightRazorTurn = Quaternion.Normalize(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.36f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.20f));

    private static readonly Color SteelColor = new(0.78f, 0.82f, 0.88f, 1f);
    private static readonly Color DarkIronColor = new(0.36f, 0.38f, 0.42f, 1f);
    private static readonly Color BrassColor = new(0.84f, 0.68f, 0.34f, 1f);
    private static readonly Color LeatherColor = new(0.36f, 0.23f, 0.14f, 1f);
    private static readonly Color AshWoodColor = new(0.56f, 0.40f, 0.24f, 1f);
    private static readonly Color White = new(1f, 1f, 1f, 1f);

    private readonly IEngineContext engine;
    private readonly ProductContent content;
    private readonly WanderingFighting fighting;
    private readonly Dictionary<string, (MeshResource? Mesh, Appearance Look, Vector3 GripOffset, Quaternion LocalTurn, HeldSocket? Socket)> weapons = [];
    private readonly Dictionary<string, (Appearance Look, Vector3 Offset, Quaternion Turn)> offHandItems = [];
    private readonly List<RenderResource> glbSources = [];
    private readonly Dictionary<(string Weapon, string Clip), string> fittedClips = [];
    private Material? metalMaterial;
    private Material? woodMaterial;
    private FirstPersonArms? arms;
    private string? loadProblem;
    private string? glbProblem;
    private bool initialized;
    private bool armsPublished;
    private bool weaponPublished;
    private bool disposed;

    private float pendingLeadSeconds;
    private float swayPhase;
    private Vector3 swayMove;
    private Vector3 swayTurn;
    private float cameraMotionScale = 1f;

    /// <summary>Player's Engine Camera Motion option scale [0..1] damping first-person walk/sprint sway (#12646).</summary>
    internal float CameraMotionScale
    {
        get => cameraMotionScale;
        set => cameraMotionScale = Math.Clamp(value, 0f, 1f);
    }

    private float recoilElapsed = RecoilDurationSeconds;
    private float recoilStrength;
    private bool wasGrounded = true;
    private float landingElapsed = LandingDurationSeconds;
    private readonly HandResponse handResponse = new();
    private bool armoryReloadDriven;
    private float armoryReloadProgress;
    private bool manualWeaponClipOverride;
    private float weaponClipDurationFallback = 2.0f;

    private bool aimingDownSights;
    private float adsBlend;
    private bool raisingFromStow;
    private bool lastWasStowed;
    private string lastObservedShownId = WeaponCatalog.BladeId;
    private AnimationInstance? weaponAnimInstance;
    private string? weaponAnimForId;
    private string? activeWeaponClip;
    private string? pendingWeaponClip;
    private float? pendingWeaponSampleTime;
    private bool pendingWeaponLoop;
    private bool weaponReloadActive;
    private float weaponReloadClock;
    private float? weaponReloadFrozenSample;
    private Appearance? socketBayonetLook;
    private Appearance? swordBayonetLook;
    private Appearance? dragoonStockLook;
    private bool bayonetFixed;
    private bool bayonetHung;
    private string? bayonetHungForId;
    private bool shoulderStockAttached;
    private bool stockHung;
    private string? stockHungForId;
    private bool weaponHung;
    private string? weaponHungForId;
    private string? lastWeaponJoint;
    private AppearanceFact? lastArmsFact;
    private AppearanceFact? lastWeaponFact;
    private AppearanceFact? lastBayonetFact;
    private AppearanceFact? lastStockFact;

    private (Vector3 Grip, Quaternion Look)? ridden;

    internal FirstPersonHeldView(IEngineContext engine, ProductContent content, WanderingFighting fighting)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.content = content ?? throw new ArgumentNullException(nameof(content));
        this.fighting = fighting ?? throw new ArgumentNullException(nameof(fighting));
    }

    internal void Start()
    {
        if (disposed || initialized) return;
        initialized = true;
        TryLoadParahumanArms();
        BuildWeaponMeshes();
    }

    private string CurrentShownWeaponId =>
        WeaponCatalog.FromHeldRightId(fighting.Hands.ShownOf(Hands.Right));

    private string CurrentRequestedWeaponId =>
        WeaponCatalog.FromHeldRightId(fighting.Hands.RequestedOf(Hands.Right));

    internal bool ArmsLoaded => arms is not null;
    internal bool UsesAuthoredGlb(string weaponId) => weapons.TryGetValue(weaponId, out var w) && w.Mesh is null;
    internal bool LanternLoaded => offHandItems.ContainsKey("lantern");
    internal bool OffHandItemLoaded(string itemId) => offHandItems.ContainsKey(itemId);
    internal string? GlbProblem => glbProblem;
    internal string StatusSummary
    {
        get
        {
            if (arms is null)
                return $"unavailable ({loadProblem ?? "not loaded"})";
            HeldSample right = fighting.SampleRight;
            string shown = WeaponCatalog.FromHeldRightId(right.Shown);
            return $"parahuman-traveler (weapon={shown}, phase={right.Phase}, lowered={right.Lowered:F2}, support={right.Support}, ready={!right.IsStowed}, ads={IsAimingDownSights}, clip={arms.Clip.Playing?.Clip} blend={arms.Clip.Blend:F2} wristTurnedBack={arms.WristClamp.Main.Clamped:F1}{(glbProblem is not null ? $", glbErr={glbProblem}" : "")})";
        }
    }

    /// <summary>Read-only projection of whether the right hand is drawn rather than stowed (<see cref="HeldHands"/>, #13194).</summary>
    internal bool WeaponReady => !fighting.SampleRight.IsStowed;

    internal bool IsAimingDownSights => aimingDownSights && WeaponReady && WeaponCatalog.IsFirearm(CurrentShownWeaponId);
    /// <summary>How far the gun has come up to the eye, eased as its carry is, and the field of view it is aimed through.</summary>
    internal (float Amount, float FieldOfViewDegrees) AimView =>
        (adsBlend * adsBlend * (3f - (2f * adsBlend)), ProfileForWeapon(CurrentShownWeaponId).AdsFieldOfViewDegrees);
    internal bool BayonetFixed => bayonetFixed;
    internal bool ShoulderStockAttached => shoulderStockAttached;

    internal void SetAimingDownSights(bool aiming)
    {
        aimingDownSights = aiming && WeaponReady && WeaponCatalog.IsFirearm(CurrentRequestedWeaponId);
    }

    /// <summary>Attaches or detaches a period walnut/brass shoulder stock on compatible horse-pistol revolvers (e.g. 1848 Dragoon).</summary>
    internal bool SetShoulderStockAttached(bool attached)
    {
        string targetId = CurrentShownWeaponId;
        if (!WeaponCatalog.SupportsDetachableStock(targetId) && !WeaponCatalog.SupportsDetachableStock(CurrentRequestedWeaponId))
            return false;
        shoulderStockAttached = attached;
        stockHung = false;
        return true;
    }

    /// <summary>Fixes or unfixes a compatible bayonet on the active military long arm (socket, side-bar sword, or blunderbuss spring bayonet).</summary>
    internal bool SetBayonetFixed(bool fixedState)
    {
        string targetId = WeaponCatalog.BayonetMountFor(CurrentShownWeaponId) != BayonetMountKind.None
            ? CurrentShownWeaponId
            : CurrentRequestedWeaponId;
        BayonetMountKind mount = WeaponCatalog.BayonetMountFor(targetId);
        if (mount == BayonetMountKind.None)
            return false;
        bayonetFixed = fixedState;
        bayonetHung = false;
        if (mount == BayonetMountKind.IntegratedSpring)
        {
            if (fixedState)
                PlayWeaponClip("bayonet_deploy", sampleTimeSeconds: 0.72f, loop: false);
            else
                PlayWeaponClip("idle", sampleTimeSeconds: null, loop: true);
        }
        return true;
    }

    /// <summary>Resets presentation-only weapon clip/attachment flags when the shown firearm changes (#13194).</summary>
    internal void OnWeaponChanged(string weaponId)
    {
        bayonetFixed = false;
        bayonetHung = false;
        bayonetHungForId = null;
        shoulderStockAttached = false;
        stockHung = false;
        stockHungForId = null;
        weaponReloadActive = false;
        weaponReloadClock = 0f;
        weaponReloadFrozenSample = null;
        armoryReloadDriven = false;
        armoryReloadProgress = 0f;
        manualWeaponClipOverride = false;
        if (WeaponCatalog.IsFirearm(weaponId))
        {
            pendingWeaponClip = "idle";
            pendingWeaponSampleTime = null;
            pendingWeaponLoop = true;
        }
        else
        {
            pendingWeaponClip = null;
            pendingWeaponSampleTime = null;
            activeWeaponClip = null;
        }
    }

    /// <summary>Plays or samples a named lock/ramrod animation clip (`idle`, `cock`, `fire`, `fire_left`, `reload_ram`) on the active rigged firearm.</summary>
    internal bool PlayWeaponClip(string clipName, float? sampleTimeSeconds = null, bool loop = false, bool fromCommand = false)
    {
        if (!WeaponCatalog.IsFirearm(CurrentRequestedWeaponId) && !WeaponCatalog.IsFirearm(CurrentShownWeaponId))
            return false;
        manualWeaponClipOverride = fromCommand;
        pendingWeaponClip = clipName;
        pendingWeaponSampleTime = sampleTimeSeconds;
        pendingWeaponLoop = loop;
        activeWeaponClip = clipName;
        if (string.Equals(clipName, "reload_ram", StringComparison.OrdinalIgnoreCase))
        {
            armoryReloadDriven = false;
            weaponReloadActive = true;
            weaponReloadClock = 0f;
            weaponReloadFrozenSample = sampleTimeSeconds;
        }
        else
        {
            armoryReloadDriven = false;
            weaponReloadActive = false;
            weaponReloadClock = 0f;
            weaponReloadFrozenSample = null;
        }
        return true;
    }

    /// <summary>Feeds post-collision player body displacement and landing speed into the critically damped grip inertia spring (#12145).</summary>
    internal void PushMotionImpulse(float landingSpeed, Vector3 displacement, Vector3 forward) =>
        handResponse.Impulse(landingSpeed, displacement, forward);

    /// <summary>Feeds a melee/shot contact impulse into the grip inertia spring (#12145).</summary>
    internal void PushContactImpulse(Vector3 impulse, Vector3 forward, bool loose) =>
        handResponse.Contact(impulse, forward, loose);

    /// <summary>
    /// Synchronizes first-person arm and mechanical firearm clip playback with <see cref="FirearmArmory"/>'s
    /// resumable reload timeline and spent-hammer resting pose (#12145).
    /// </summary>
    internal void SyncArmoryReload(
        bool reloading,
        float progressNormalized,
        string? mechanicalClip,
        float mechanicalNormalized,
        bool emptySpentHammer,
        bool swinging)
    {
        if (manualWeaponClipOverride)
            return;

        if (reloading)
        {
            armoryReloadDriven = true;
            armoryReloadProgress = Math.Clamp(progressNormalized, 0f, 1f);
            weaponReloadActive = true;
            weaponReloadFrozenSample = null;

            if (!swinging && !string.IsNullOrEmpty(mechanicalClip))
            {
                float clipDuration = string.Equals(mechanicalClip, "cock", StringComparison.OrdinalIgnoreCase)
                    ? 0.40f
                    : weaponClipDurationFallback;
                float sampleSec = string.Equals(mechanicalClip, "idle", StringComparison.OrdinalIgnoreCase)
                    ? 0f
                    : Math.Clamp(mechanicalNormalized, 0f, 0.98f) * clipDuration;
                pendingWeaponClip = mechanicalClip;
                pendingWeaponSampleTime = sampleSec;
                pendingWeaponLoop = false;
                activeWeaponClip = mechanicalClip;
            }
            return;
        }

        string shownWeaponId = CurrentShownWeaponId;
        if (armoryReloadDriven)
        {
            armoryReloadDriven = false;
            weaponReloadActive = false;
            weaponReloadClock = 0f;
            weaponReloadFrozenSample = null;
            if (!swinging && WeaponCatalog.IsFirearm(shownWeaponId))
            {
                pendingWeaponClip = emptySpentHammer ? "fire" : "idle";
                pendingWeaponSampleTime = emptySpentHammer ? 0.35f : null;
                pendingWeaponLoop = !emptySpentHammer;
                activeWeaponClip = pendingWeaponClip;
            }
        }
        else if (!swinging && emptySpentHammer && WeaponCatalog.IsFirearm(shownWeaponId)
            && string.Equals(activeWeaponClip, "idle", StringComparison.OrdinalIgnoreCase))
        {
            // Keep the hammer visibly down in its struck pose while the chamber/barrel is spent.
            pendingWeaponClip = "fire";
            pendingWeaponSampleTime = 0.35f;
            pendingWeaponLoop = false;
            activeWeaponClip = "fire";
        }
    }

    internal void TriggerRecoil(float strength = 1.0f)
    {
        recoilElapsed = 0f;
        recoilStrength = Math.Clamp(strength, 0.3f, 1.8f);
    }

    internal void MarkUnpublished() => armsPublished = false;

    internal void Step(float deltaSeconds, float horizontalSpeed, bool grounded, bool swinging)
    {
        if (disposed || deltaSeconds <= 0f) return;

        pendingLeadSeconds += deltaSeconds;

        // Subtle walk/sprint figure-8 sway + stride pitch, damped down during an active weapon swing or iron-sight ADS;
        // standing still settles into a dead-calm neutral rest pose with zero idle bob or jitter.
        float speedShare = grounded && horizontalSpeed > 0.25f ? Math.Clamp(horizontalSpeed / 5.5f, 0f, 1.35f) : 0f;
        float swayScale = (swinging ? 0.25f : 1f) * (1f - (0.72f * adsBlend)) * cameraMotionScale;
        swayPhase += deltaSeconds * (speedShare > 0f ? 6.8f + (speedShare * 2.2f) : 0f);
        float targetX = MathF.Cos(swayPhase) * (0.009f * speedShare) * swayScale;
        float targetY = MathF.Abs(MathF.Sin(swayPhase)) * (-0.012f * speedShare) * swayScale;
        float targetZ = (speedShare > 0.85f ? -0.012f * (speedShare - 0.85f) : 0f) * swayScale;
        float targetPitch = MathF.Sin(swayPhase * 2f) * (1.1f * speedShare) * swayScale;
        float targetRoll = MathF.Cos(swayPhase) * (1.5f * speedShare) * swayScale;
        float lerp = Math.Clamp(deltaSeconds * 12f, 0f, 1f);
        swayMove = Vector3.Lerp(swayMove, new Vector3(targetX, targetY, targetZ), lerp);
        swayTurn = Vector3.Lerp(swayTurn, new Vector3(targetPitch, 0f, targetRoll), lerp);

        if (!wasGrounded && grounded)
            landingElapsed = 0f;
        wasGrounded = grounded;
        if (landingElapsed < LandingDurationSeconds)
            landingElapsed = MathF.Min(LandingDurationSeconds, landingElapsed + deltaSeconds);
        handResponse.Step(deltaSeconds);

        HeldSample rightSample = fighting.SampleRight;
        string shownWeaponId = WeaponCatalog.FromHeldRightId(rightSample.Shown);
        if (!string.Equals(lastObservedShownId, shownWeaponId, StringComparison.OrdinalIgnoreCase))
        {
            lastObservedShownId = shownWeaponId;
            raisingFromStow = false;
        }
        if (lastWasStowed && !rightSample.IsStowed && rightSample.Lowered > 1e-4f)
            raisingFromStow = true;
        else if (rightSample.Lowered <= 1e-4f || rightSample.IsStowed)
            raisingFromStow = false;
        lastWasStowed = rightSample.IsStowed;

        if (weaponReloadActive && !armoryReloadDriven && weaponReloadFrozenSample is null)
        {
            MeleeAnimProfile relProfile = ProfileForWeapon(shownWeaponId);
            weaponReloadClock += deltaSeconds;
            if (relProfile.ReloadSeconds <= 0f || weaponReloadClock >= relProfile.ReloadSeconds)
            {
                weaponReloadActive = false;
                weaponReloadClock = 0f;
                activeWeaponClip = "idle";
            }
        }

        MeleeAnimProfile activeProfile = ProfileForWeapon(shownWeaponId);
        bool wantsAds = aimingDownSights
            && !rightSample.IsStowed
            && rightSample.IsDrawn
            && !weaponReloadActive
            && WeaponCatalog.IsFirearm(shownWeaponId)
            && activeProfile.AdsIdleClip is not null;
        float adsTarget = wantsAds ? 1f : 0f;
        float adsStep = deltaSeconds / MathF.Max(0.10f, activeProfile.AdsTransitionSeconds);
        adsBlend = adsBlend < adsTarget
            ? MathF.Min(adsTarget, adsBlend + adsStep)
            : MathF.Max(adsTarget, adsBlend - adsStep);

        if (recoilElapsed < RecoilDurationSeconds)
            recoilElapsed = MathF.Min(RecoilDurationSeconds, recoilElapsed + deltaSeconds);
    }

    internal IEnumerable<AppearanceFact> Facts(WanderingFighting fighting, bool visible)
    {
        if (disposed || arms is null || !visible)
            yield break;

        HeldSample rightSample = fighting.Hands.Sample(Hands.Right, fighting.PlayerDoing);
        HeldSample leftSample = fighting.Hands.Sample(Hands.Left, fighting.PlayerDoing);
        string shownWeaponId = WeaponCatalog.FromHeldRightId(rightSample.Shown);

        if (rightSample.IsStowed && !rightSample.Visible)
        {
            pendingLeadSeconds = 0f;
            armsPublished = false;
            weaponPublished = false;
            lastArmsFact = null;
            lastWeaponFact = null;
            lastWeaponJoint = null;
            lastBayonetFact = null;
            lastStockFact = null;

            if (leftSample.Visible && leftSample.Shown is string offStowedId && offHandItems.TryGetValue(offStowedId, out var offHandStowed))
            {
                Vector3 offDrop = new(0f, -OffHandYieldDropMetres * leftSample.LoweredEased, 0f);
                Vector3 offPitch = new(OffHandYieldPitchDegrees * leftSample.LoweredEased, 0f, 0f);
                Vector3 offHandPos = OffHandUtilityGrip + offHandStowed.Offset + offDrop + (swayMove * 0.75f);
                Quaternion offHandTurn = Quaternion.Normalize(HeldFrames.Turn((swayTurn * 0.6f) + offPitch) * offHandStowed.Turn);
                yield return new AppearanceFact(
                    ProductIds.FirstPersonOffHandObject,
                    false,
                    0UL,
                    new Transform(offHandPos, offHandTurn, Vector3.One),
                    offHandStowed.Look,
                    true,
                    RenderLayer.Viewmodel);
            }
            yield break;
        }

        float leadDt = pendingLeadSeconds;
        pendingLeadSeconds = 0f;

        MeleeAnimProfile profile = ProfileForWeapon(shownWeaponId);
        bool inAds = (aimingDownSights || adsBlend > 0.20f)
            && !rightSample.IsStowed
            && rightSample.IsDrawn
            && !weaponReloadActive
            && profile.AdsIdleClip is not null;
        bool raisingEquip = rightSample.Phase == HeldPhase.Raising
            && !raisingFromStow
            && !fighting.Busy
            && !profile.UsesClipLeftHand;
        bool playingReload = !fighting.Busy
            && !raisingEquip
            && weaponReloadActive
            && profile.ReloadClip is not null
            && profile.ReloadSeconds > 0f;
        ArmClip attackClip = inAds && profile.AdsAttackClip is ArmClip adsAtk
            ? adsAtk
            : profile.AttackClip;
        ArmClipFrame frame;
        if (!fighting.IsReeling
            && HeldTimeline.ClipAt(fighting.PlayerDoing, Hands.Right, attackClip) is ArmClipFrame liveAttackFrame)
        {
            frame = liveAttackFrame;
        }
        else if (raisingEquip)
        {
            frame = new ArmClipFrame(
                profile.EquipClip,
                Math.Clamp(1f - rightSample.Lowered, 0f, 1f),
                Fade: 0.06f);
        }
        else if (playingReload && profile.ReloadClip is string relClip)
        {
            float relNorm = armoryReloadDriven
                ? armoryReloadProgress
                : Math.Clamp((weaponReloadFrozenSample ?? weaponReloadClock) / profile.ReloadSeconds, 0f, 1f);
            frame = new ArmClipFrame(relClip, relNorm, Fade: 0.12f);
        }
        else if (inAds && profile.AdsIdleClip is string adsIdle)
        {
            float adsFade = MathF.Max(0.12f, profile.AdsTransitionSeconds * 0.85f);
            frame = new ArmClipFrame(adsIdle, HoldTime, Fade: adsFade);
        }
        else
        {
            float idleFade = adsBlend > 0.01f ? MathF.Max(0.14f, profile.AdsTransitionSeconds * 0.85f) : 0.10f;
            frame = new ArmClipFrame(profile.IdleClip, HoldTime, Fade: idleFade);
        }

        float adsSmooth = adsBlend * adsBlend * (3f - (2f * adsBlend));
        // Quadratic ease-in on Z so the baked spine lean-back leads before Carry.Z pulls the breech to the cheek.
        float adsDepthBlend = adsBlend * adsBlend;
        Vector3 profileCarry = new(
            profile.IdleCarryOffset.X + ((profile.AdsCarryOffset.X - profile.IdleCarryOffset.X) * adsSmooth),
            profile.IdleCarryOffset.Y + ((profile.AdsCarryOffset.Y - profile.IdleCarryOffset.Y) * adsSmooth),
            profile.IdleCarryOffset.Z + ((profile.AdsCarryOffset.Z - profile.IdleCarryOffset.Z) * adsDepthBlend));

        Vector3 hipTurn = new(profile.IdlePitchDegrees * (1f - adsSmooth), 0f, 0f);

        float guardFactor = !WeaponCatalog.IsFirearm(shownWeaponId) ? Math.Clamp(fighting.GuardHeight, 0f, 1f) : 0f;
        float guardSmooth = guardFactor * guardFactor * (3f - (2f * guardFactor));
        Vector3 guardMove = GuardRaiseCarry * guardSmooth;
        Vector3 guardTurn = GuardRaiseTurn * guardSmooth;

        (Vector3 transitionMove, Vector3 transitionTurn) = SampleHeldTransition(in rightSample);

        if (armsPublished)
        {
            arms.Lead(frame with { Clip = FittedClip(arms, shownWeaponId, frame.Clip) }, leadDt);
            (Vector3 recoilMove, Vector3 recoilTurn) = SampleRecoil();
            (Vector3 landMove, Vector3 landTurn) = SampleLanding();
            Vector3 inertiaMove = handResponse.CarryOffset(adsSmooth, cameraMotionScale);
            arms.Carry = ClipCarry + profileCarry + swayMove + inertiaMove + recoilMove + transitionMove + landMove + guardMove;
            arms.CarryTurn = HeldFrames.Turn(hipTurn + swayTurn + recoilTurn + transitionTurn + landTurn + guardTurn);
            ridden = arms.Clip.Led > 0f ? arms.Ride(MainAim(shownWeaponId)) : null;
        }
        else
        {
            arms.Carry = ClipCarry + profileCarry + transitionMove + guardMove;
            arms.CarryTurn = HeldFrames.Turn(hipTurn + transitionTurn + guardTurn);
            ridden = null;
        }

        weaponPublished = false;
        lastArmsFact = null;
        lastWeaponFact = null;
        lastWeaponJoint = null;
        lastBayonetFact = null;
        lastStockFact = null;

        AppearanceFact armsFact = arms.Fact(true);
        lastArmsFact = armsFact;
        yield return armsFact;

        if (rightSample.Visible && weapons.TryGetValue(shownWeaponId, out var meshInfo))
        {
            if (meshInfo.Socket is var (handBone, socketTransform, _))
            {
                weaponPublished = true;
                AppearanceFact weaponFact = new(
                    ProductIds.FirstPersonWeaponObject,
                    true,
                    ProductIds.FirstPersonArmsObject,
                    socketTransform,
                    meshInfo.Look,
                    true,
                    RenderLayer.Viewmodel);
                lastWeaponFact = weaponFact;
                lastWeaponJoint = handBone;
                yield return weaponFact;
            }
            else if (ridden is { } hold)
            {
                weaponPublished = true;
                Quaternion weaponTurn = Quaternion.Normalize(hold.Look * meshInfo.LocalTurn);
                Vector3 weaponPos = hold.Grip - Vector3.Transform(meshInfo.GripOffset, hold.Look);
                Transform weaponTransform = new(weaponPos, weaponTurn, Vector3.One);
                AppearanceFact weaponFact = new(
                    ProductIds.FirstPersonWeaponObject,
                    false,
                    0UL,
                    weaponTransform,
                    meshInfo.Look,
                    true,
                    RenderLayer.Viewmodel);
                lastWeaponFact = weaponFact;
                yield return weaponFact;
            }

            if (weaponPublished && bayonetFixed && TryResolveBayonetLook(shownWeaponId) is Appearance bayLook)
            {
                AppearanceFact bayonetFact = new(
                    ProductIds.FirstPersonBayonetObject,
                    true,
                    ProductIds.FirstPersonWeaponObject,
                    new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One),
                    bayLook,
                    true,
                    RenderLayer.Viewmodel);
                lastBayonetFact = bayonetFact;
                yield return bayonetFact;
            }

            if (weaponPublished && shoulderStockAttached && WeaponCatalog.SupportsDetachableStock(shownWeaponId) && dragoonStockLook is Appearance stockLook)
            {
                AppearanceFact stockFact = new(
                    ProductIds.FirstPersonStockObject,
                    true,
                    ProductIds.FirstPersonWeaponObject,
                    new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One),
                    stockLook,
                    true,
                    RenderLayer.Viewmodel);
                lastStockFact = stockFact;
                yield return stockFact;
            }
        }

        if (leftSample.Visible && leftSample.Shown is string offId && offHandItems.TryGetValue(offId, out var offHand))
        {
            Vector3 offDrop = new(0f, -OffHandYieldDropMetres * leftSample.LoweredEased, 0f);
            Vector3 offPitch = new(OffHandYieldPitchDegrees * leftSample.LoweredEased, 0f, 0f);
            Vector3 offHandPos = OffHandUtilityGrip + offHand.Offset + offDrop + (swayMove * 0.75f);
            Quaternion offHandTurn = Quaternion.Normalize(HeldFrames.Turn((swayTurn * 0.6f) + offPitch) * offHand.Turn);
            yield return new AppearanceFact(
                ProductIds.FirstPersonOffHandObject,
                false,
                0UL,
                new Transform(offHandPos, offHandTurn, Vector3.One),
                offHand.Look,
                true,
                RenderLayer.Viewmodel);
        }
    }

    internal void AfterAppearanceSnapshot(bool drawn)
    {
        if (disposed || arms is null) return;
        HeldSample rightSample = fighting.SampleRight;
        if (!drawn || (rightSample.IsStowed && !rightSample.Visible))
        {
            armsPublished = false;
            weaponHung = false;
            bayonetHung = false;
            stockHung = false;
            return;
        }

        HeldSample leftSample = fighting.SampleLeft;
        string shownWeaponId = WeaponCatalog.FromHeldRightId(rightSample.Shown);
        armsPublished = true;
        arms.Reach(MainAim(shownWeaponId), OffAim(in rightSample, in leftSample));
        SyncJointAttachments(shownWeaponId);
        SyncWeaponAnimationInstance(shownWeaponId);
    }

    private void SyncJointAttachments(string shownWeaponId)
    {
        if (!weaponPublished || lastWeaponFact is not AppearanceFact wf)
        {
            weaponHung = false;
            weaponHungForId = null;
            bayonetHung = false;
            bayonetHungForId = null;
            stockHung = false;
            stockHungForId = null;
            return;
        }

        bool wantWeaponAttach = lastArmsFact is not null && !string.IsNullOrEmpty(lastWeaponJoint);
        bool wantBayonetAttach = bayonetFixed && lastBayonetFact is not null;
        bool wantStockAttach = shoulderStockAttached && lastStockFact is not null;

        bool weaponCurrent = !wantWeaponAttach || (weaponHung && string.Equals(weaponHungForId, shownWeaponId, StringComparison.Ordinal));
        bool bayonetCurrent = wantBayonetAttach
            ? (bayonetHung && string.Equals(bayonetHungForId, shownWeaponId, StringComparison.Ordinal))
            : !bayonetHung;
        bool stockCurrent = wantStockAttach
            ? (stockHung && string.Equals(stockHungForId, shownWeaponId, StringComparison.Ordinal))
            : !stockHung;

        if (weaponCurrent && bayonetCurrent && stockCurrent)
            return;

        // Publish all active joint attachments together in one atomic batch so attaching a bayonet or shoulder stock
        // never overwrites or drops FirstPersonWeaponObject's own hand_r MeshJointAttachment.
        List<AppearanceFact> facts = [];
        List<MeshJointAttachment> attachments = [];

        if (wantWeaponAttach && lastArmsFact is AppearanceFact af && lastWeaponJoint is string weaponJoint)
        {
            facts.Add(af);
            facts.Add(wf);
            attachments.Add(new MeshJointAttachment(ProductIds.FirstPersonWeaponObject, weaponJoint));
        }
        else if (wantBayonetAttach || wantStockAttach)
        {
            facts.Add(wf);
        }

        if (wantBayonetAttach && lastBayonetFact is AppearanceFact bf)
        {
            facts.Add(bf);
            attachments.Add(new MeshJointAttachment(ProductIds.FirstPersonBayonetObject, BayonetJointName));
        }

        if (wantStockAttach && lastStockFact is AppearanceFact sf)
        {
            facts.Add(sf);
            attachments.Add(new MeshJointAttachment(ProductIds.FirstPersonStockObject, StockJointName));
        }

        if (attachments.Count > 0)
        {
            engine.Graphics.PublishChanges(new(
                facts.ToArray(),
                ReadOnlyMemory<ulong>.Empty,
                attachments.ToArray()));
        }

        weaponHung = wantWeaponAttach;
        weaponHungForId = wantWeaponAttach ? shownWeaponId : null;
        bayonetHung = wantBayonetAttach;
        bayonetHungForId = wantBayonetAttach ? shownWeaponId : null;
        stockHung = wantStockAttach;
        stockHungForId = wantStockAttach ? shownWeaponId : null;
    }

    private Appearance? TryResolveBayonetLook(string weaponId) => WeaponCatalog.BayonetMountFor(weaponId) switch
    {
        BayonetMountKind.Socket => socketBayonetLook,
        BayonetMountKind.SwordBar => swordBayonetLook,
        _ => null,
    };

    private void SyncWeaponAnimationInstance(string shownWeaponId)
    {
        if (!weaponPublished || !WeaponCatalog.IsFirearm(shownWeaponId) || !weapons.TryGetValue(shownWeaponId, out var meshInfo))
        {
            weaponAnimInstance?.Dispose();
            weaponAnimInstance = null;
            weaponAnimForId = null;
            return;
        }

        if (weaponAnimInstance is null || !string.Equals(weaponAnimForId, shownWeaponId, StringComparison.Ordinal))
        {
            weaponAnimInstance?.Dispose();
            weaponAnimInstance = engine.Animation.CreateInstance(
                new AnimationInstanceRequest(meshInfo.Look, ProductIds.FirstPersonWeaponObject));
            weaponAnimForId = shownWeaponId;
            pendingWeaponClip ??= "idle";
        }

        if (pendingWeaponClip is string clip)
        {
            if (pendingWeaponSampleTime is float sampleTime)
            {
                engine.Animation.SetPlayback(new AnimationPlaybackRequest(
                    weaponAnimInstance,
                    AnimationPlaybackKind.Sample,
                    clip,
                    AnimationLoopMode.Once,
                    0f,
                    1f,
                    false,
                    0f,
                    false,
                    sampleTime));
            }
            else
            {
                engine.Animation.SetPlayback(new AnimationPlaybackRequest(
                    weaponAnimInstance,
                    AnimationPlaybackKind.Play,
                    clip,
                    pendingWeaponLoop ? AnimationLoopMode.Repeat : AnimationLoopMode.Once,
                    1f,
                    1f,
                    true,
                    0.06f,
                    false,
                    0f));
            }
            activeWeaponClip = clip;
            pendingWeaponClip = null;
            pendingWeaponSampleTime = null;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        weaponAnimInstance?.Dispose();
        weaponAnimInstance = null;
        weaponAnimForId = null;
        arms?.Dispose();
        arms = null;
        socketBayonetLook?.Dispose();
        socketBayonetLook = null;
        dragoonStockLook?.Dispose();
        dragoonStockLook = null;
        // swordBayonetLook is owned by weapons[SwordBayonetId] if loaded as standalone weapon
        swordBayonetLook = null;
        foreach (var entry in weapons.Values)
        {
            entry.Look.Dispose();
            entry.Mesh?.Dispose();
        }
        weapons.Clear();
        foreach (var entry in offHandItems.Values)
            entry.Look.Dispose();
        offHandItems.Clear();
        foreach (RenderResource source in glbSources)
            source.Dispose();
        glbSources.Clear();
        metalMaterial?.Dispose();
        woodMaterial?.Dispose();
        metalMaterial = null;
        woodMaterial = null;
    }

    /// <summary>
    /// The shown weapon's own copy of a clip (`FPS_Pistol_Idle@dueling_pistol`), whose fingers, support hand and sights
    /// were solved on that weapon, or the plain clip for the weapon its family's clips were baked on.
    /// </summary>
    private string FittedClip(FirstPersonArms arms, string shownWeaponId, string clip)
    {
        if (!weapons.TryGetValue(shownWeaponId, out var held) || held.Socket is not { } socket) return clip;
        if (!fittedClips.TryGetValue((socket.Weapon, clip), out string? fitted))
        {
            string own = $"{clip}@{socket.Weapon}";
            fittedClips[(socket.Weapon, clip)] = fitted = arms.Clips.Contains(own) ? own : clip;
        }
        return fitted;
    }

    private HandAim MainAim(string shownWeaponId)
    {
        MeleeAnimProfile profile = ProfileForWeapon(shownWeaponId);
        Vector3 grip = ridden?.Grip ?? new Vector3(0.24f, -0.24f, -0.45f);
        Quaternion look = ridden?.Look ?? Quaternion.Identity;
        // ShapeClip: false so our baked FPS_* motion specs drive the closed-fist finger & thumb hilt grasp directly.
        return new HandAim(grip, look, profile.HandHold, 0f, ElbowPole, ShapeClip: false);
    }

    private HandAim OffAim(in HeldSample rightSample, in HeldSample leftSample)
    {
        Vector3 leftPole = HeldFrames.Mirror(ElbowPole);
        if (leftSample.Visible && leftSample.Shown is string offId && offHandItems.ContainsKey(offId))
        {
            Vector3 offDrop = new(0f, -OffHandYieldDropMetres * leftSample.LoweredEased, 0f);
            return new HandAim(
                OffHandUtilityGrip + offDrop + (swayMove * 0.75f),
                Quaternion.Identity,
                OffHandUtilityHold,
                0f,
                leftPole,
                Reach: 1f);
        }

        // For rifles/longarms using a support hand, blend smoothly back along Doing's recovery when Support == Returning (#13194).
        if (rightSample.Support == SupportState.Returning)
        {
            float share = Math.Clamp(rightSample.SupportShare, 0f, 1f);
            Vector3 target = Vector3.Lerp(OffHandRestGrip, OffHandUtilityGrip, share);
            return new HandAim(target, Quaternion.Identity, null, 0f, leftPole, Reach: 1f - share, ShapeClip: false);
        }

        if (rightSample.Support == SupportState.Away)
        {
            return new HandAim(OffHandRestGrip, Quaternion.Identity, null, 0f, leftPole, Reach: 1f, ShapeClip: false);
        }

        // All 1H/2H melee, tools, polearms, fists, pistols, and shouldered longarms are solved offline
        // via asset-studio weaponIk + lockOffHand directly into the baked FPS_* clips in parahuman-traveler.glb,
        // so Reach: 0f + ShapeClip: false lets the baked left arm & finger curl drive cleanly with zero runtime IK drift.
        return new HandAim(OffHandRestGrip, Quaternion.Identity, null, 0f, leftPole, Reach: 0f, ShapeClip: false);
    }

    private (Vector3 Move, Vector3 Turn) SampleLanding()
    {
        if (landingElapsed >= LandingDurationSeconds)
            return (Vector3.Zero, Vector3.Zero);
        float u = landingElapsed / LandingDurationSeconds;
        float dip = MathF.Sin(u * MathF.PI) * MathF.Pow(1f - u, 1.4f);
        return (new Vector3(0f, -0.022f * dip, 0.008f * dip), new Vector3(-3.2f * dip, 0f, 0f));
    }

    private (Vector3 Move, Vector3 Turn) SampleRecoil()
    {
        if (recoilElapsed >= RecoilDurationSeconds)
            return (Vector3.Zero, Vector3.Zero);
        float u = recoilElapsed / RecoilDurationSeconds;
        float wave = MathF.Sin(u * MathF.PI) * MathF.Pow(1f - u, 1.5f) * recoilStrength;
        // An aimed gun is right in front of the eye and its clip already kicks: a second kick puts its lock in the camera.
        wave *= 1f - adsBlend;
        return (new Vector3(0f, 0.015f * wave, 0.045f * wave), new Vector3(9f * wave, -4f * wave, 5f * wave));
    }

    private (Vector3 Move, Vector3 Turn) SampleHeldTransition(in HeldSample sample)
    {
        Vector3 move = Vector3.Zero;
        Vector3 turn = Vector3.Zero;

        float eased = sample.LoweredEased;
        if (eased > 0.0001f)
        {
            bool stowCurve = sample.IsStowed || raisingFromStow;
            float drop = stowCurve ? HolsterDropMetres : SwapDropMetres;
            float pitch = stowCurve ? HolsterPitchDegrees : SwapPitchDegrees;
            move.Y -= drop * eased;
            turn.X += pitch * eased;
        }

        if (sample.Phase == HeldPhase.Regripping && sample.Regrip < 0.9999f)
        {
            float settle = MathF.Sin((1f - sample.Regrip) * MathF.PI);
            turn.Z += RegripRollDegrees * settle;
        }

        return (move, turn);
    }

    private void TryLoadParahumanArms()
    {
        try
        {
            string json = content.ReadText(RigPath);
            ArmRig rig = JsonSerializer.Deserialize(json, FirstPersonRigJson.Default.ArmRig)
                ?? throw new InvalidOperationException($"Empty rig JSON at '{RigPath}'.");
            HeldArms heldArms = new(
                ShoulderRest,
                ElbowPole,
                DefaultHold,
                BuildDefaultDigits());
            arms = new FirstPersonArms(engine.Animation, engine.Content, heldArms, rig, ProductIds.FirstPersonArmsObject);
        }
        catch (Exception ex) when (ex is EngineCallException or InvalidOperationException or JsonException)
        {
            loadProblem = ex.Message;
            arms = null;
        }
    }

    private static ArmDigits BuildDefaultDigits() => new(
        Close: new DigitBend(
            Fingers: [2f, 2f, 2f],
            Thumb: [[1f, -1f], [2f, 0f], [2f, 0f]]),
        Open: new DigitBend(
            Fingers: [-62f, -70f, -45f],
            Thumb: [[0f, 10f], [-70f, 0f], [-70f, 0f]]),
        Pose: new HandShape(
            Fingers:
            [
                [62f, 70f, 45f],
                [62f, 70f, 45f],
                [62f, 70f, 45f],
                [62f, 69f, 45f],
            ],
            Thumb:
            [
                [10f, 21f],
                [26f, -72f],
                [-23f, -75f],
            ]));

    private void BuildWeaponMeshes()
    {
        metalMaterial = engine.Graphics.CreateMaterial(
            new MaterialRequest(White, default, 0.28f, White, Vector3.Zero, 0.72f, false));
        woodMaterial = engine.Graphics.CreateMaterial(
            new MaterialRequest(White, default, 0.78f, White, Vector3.Zero, 0.04f, false));

        // Prefer authored sand3d + NB3 pixel-art GLBs when staged in content/game/held/, falling back to procedural boxes in synthetic tests.
        weapons[WeaponCatalog.BladeId] = TryLoadHeldGlb(SabreGlbPath) ?? BuildFrontierBlade();
        if (TryLoadHeldGlb(CutlassGlbPath) is { } cutlass)
            weapons[WeaponCatalog.CutlassId] = cutlass;
        if (TryLoadHeldGlb(SpadroonGlbPath) is { } spadroon)
            weapons[WeaponCatalog.SpadroonId] = spadroon;
        if (TryLoadHeldGlb(SwordBayonetGlbPath) is { } swordBayonet)
        {
            weapons[WeaponCatalog.SwordBayonetId] = swordBayonet;
            swordBayonetLook = swordBayonet.Look;
        }
        if (TryLoadHeldGlb(SocketBayonetGlbPath) is { } socketBayonet)
            socketBayonetLook = socketBayonet.Look;
        if (TryLoadHeldGlb(BowieGlbPath) is { } bowie)
            weapons[WeaponCatalog.BowieId] = bowie;
        if (TryLoadHeldGlb(DirkGlbPath) is { } dirk)
            weapons[WeaponCatalog.DirkId] = dirk;
        weapons[WeaponCatalog.HatchetId] = TryLoadHeldGlb(HatchetGlbPath) ?? BuildCampHatchet();
        if (TryLoadHeldGlb(FellingAxeGlbPath, gripOffset: FellingAxeGripOffset) is { } fellingAxe)
            weapons[WeaponCatalog.FellingAxeId] = fellingAxe;
        if (TryLoadHeldGlb(BillhookGlbPath) is { } billhook)
            weapons[WeaponCatalog.BillhookId] = billhook;
        if (TryLoadHeldGlb(PickaxeGlbPath, gripOffset: PickaxeGripOffset) is { } pickaxe)
            weapons[WeaponCatalog.PickaxeId] = pickaxe;
        if (TryLoadHeldGlb(RockPickGlbPath) is { } rockPick)
            weapons[WeaponCatalog.RockPickId] = rockPick;
        if (TryLoadHeldGlb(BlacksmithHammerGlbPath) is { } hammer)
            weapons[WeaponCatalog.BlacksmithHammerId] = hammer;
        if (TryLoadHeldGlb(HandsawGlbPath) is { } handsaw)
            weapons[WeaponCatalog.HandsawId] = handsaw;
        if (TryLoadHeldGlb(AlpenstockGlbPath, gripOffset: AlpenstockGripOffset) is { } alpenstock)
            weapons[WeaponCatalog.AlpenstockId] = alpenstock;
        if (TryLoadHeldGlb(CrowbarGlbPath, gripOffset: CrowbarGripOffset) is { } crowbar)
            weapons[WeaponCatalog.CrowbarId] = crowbar;
        if (TryLoadHeldGlb(MattockGlbPath, gripOffset: MattockGripOffset) is { } mattock)
            weapons[WeaponCatalog.MattockId] = mattock;
        if (TryLoadHeldGlb(SpadeGlbPath, gripOffset: SpadeGripOffset) is { } spade)
            weapons[WeaponCatalog.SpadeId] = spade;
        if (TryLoadHeldGlb(WoodMaulGlbPath, gripOffset: WoodMaulGripOffset) is { } woodMaul)
            weapons[WeaponCatalog.WoodMaulId] = woodMaul;
        if (TryLoadHeldGlb(HarbourGaffGlbPath, gripOffset: HarbourGaffGripOffset) is { } harbourGaff)
            weapons[WeaponCatalog.HarbourGaffId] = harbourGaff;
        if (TryLoadHeldGlb(FlintlockPistolGlbPath, gripOffset: PistolAimOffset) is { } flintlockPistol)
            weapons[WeaponCatalog.FlintlockPistolId] = flintlockPistol;
        if (TryLoadHeldGlb(PercussionPistolGlbPath, gripOffset: PistolAimOffset) is { } percussionPistol)
            weapons[WeaponCatalog.PercussionPistolId] = percussionPistol;
        if (TryLoadHeldGlb(PercussionRifleGlbPath, gripOffset: RifleAimOffset) is { } percussionRifle)
            weapons[WeaponCatalog.PercussionRifleId] = percussionRifle;
        if (TryLoadHeldGlb(FlintlockMusketGlbPath, gripOffset: RifleAimOffset) is { } flintlockMusket)
            weapons[WeaponCatalog.FlintlockMusketId] = flintlockMusket;
        if (TryLoadHeldGlb(RifledMusketGlbPath, gripOffset: RifleAimOffset) is { } rifledMusket)
            weapons[WeaponCatalog.RifledMusketId] = rifledMusket;
        if (TryLoadHeldGlb(MilitaryRifleGlbPath, gripOffset: RifleAimOffset) is { } militaryRifle)
            weapons[WeaponCatalog.MilitaryRifleId] = militaryRifle;
        if (TryLoadHeldGlb(BrassBlunderbussGlbPath, gripOffset: RifleAimOffset) is { } brassBlunderbuss)
            weapons[WeaponCatalog.BrassBlunderbussId] = brassBlunderbuss;
        if (TryLoadHeldGlb(CavalryCarbineGlbPath, gripOffset: RifleAimOffset) is { } cavalryCarbine)
            weapons[WeaponCatalog.CavalryCarbineId] = cavalryCarbine;
        if (TryLoadHeldGlb(DoubleBarrelFowlerGlbPath, gripOffset: RifleAimOffset) is { } doubleBarrelFowler)
            weapons[WeaponCatalog.DoubleBarrelFowlerId] = doubleBarrelFowler;
        if (TryLoadHeldGlb(KentuckyRifleGlbPath, gripOffset: RifleAimOffset) is { } kentuckyRifle)
            weapons[WeaponCatalog.KentuckyRifleId] = kentuckyRifle;
        if (TryLoadHeldGlb(PercussionRevolverGlbPath, gripOffset: PistolAimOffset) is { } percussionRevolver)
            weapons[WeaponCatalog.PercussionRevolverId] = percussionRevolver;
        if (TryLoadHeldGlb(DragoonRevolverGlbPath, gripOffset: PistolAimOffset) is { } dragoonRevolver)
            weapons[WeaponCatalog.DragoonRevolverId] = dragoonRevolver;
        if (TryLoadHeldGlb(DragoonShoulderStockGlbPath) is { } dragoonStock)
            dragoonStockLook = dragoonStock.Look;
        if (TryLoadHeldGlb(PepperboxRevolverGlbPath, gripOffset: PistolAimOffset) is { } pepperboxRevolver)
            weapons[WeaponCatalog.PepperboxRevolverId] = pepperboxRevolver;
        if (TryLoadHeldGlb(PocketDerringerGlbPath, gripOffset: PistolAimOffset) is { } pocketDerringer)
            weapons[WeaponCatalog.PocketDerringerId] = pocketDerringer;
        if (TryLoadHeldGlb(CoachGunGlbPath, gripOffset: RifleAimOffset) is { } coachGun)
            weapons[WeaponCatalog.CoachGunId] = coachGun;
        if (TryLoadHeldGlb(BreechCarbineGlbPath, gripOffset: RifleAimOffset) is { } breechCarbine)
            weapons[WeaponCatalog.BreechCarbineId] = breechCarbine;
        if (TryLoadHeldGlb(DuelingPistolGlbPath, gripOffset: PistolAimOffset) is { } duelingPistol)
            weapons[WeaponCatalog.DuelingPistolId] = duelingPistol;
        if (TryLoadHeldGlb(RevolvingRifleGlbPath, gripOffset: RifleAimOffset) is { } revolvingRifle)
            weapons[WeaponCatalog.RevolvingRifleId] = revolvingRifle;
        weapons[WeaponCatalog.SpearId] = TryLoadHeldGlb(SpearGlbPath, gripOffset: BoarSpearGripOffset) ?? BuildBoarSpear();

        if (TryLoadHeldGlb(LanternGlbPath, OffHandLanternTurn) is { } lantern)
            offHandItems["lantern"] = (lantern.Look, OffHandLanternOffset, OffHandLanternTurn);
        if (TryLoadHeldGlb(PitchTorchGlbPath, OffHandTorchTurn) is { } pitchTorch)
            offHandItems["pitch_torch"] = (pitchTorch.Look, OffHandTorchOffset, OffHandTorchTurn);
        if (TryLoadHeldGlb(SpyglassGlbPath, OffHandSpyglassTurn) is { } spyglass)
            offHandItems["spyglass"] = (spyglass.Look, OffHandSpyglassOffset, OffHandSpyglassTurn);
        if (TryLoadHeldGlb(CompassGlbPath, OffHandCompassTurn) is { } compass)
            offHandItems["compass"] = (compass.Look, OffHandCompassOffset, OffHandCompassTurn);
        if (TryLoadHeldGlb(OilFlaskGlbPath, OffHandOilFlaskTurn) is { } oilFlask)
            offHandItems["oil_flask"] = (oilFlask.Look, OffHandOilFlaskOffset, OffHandOilFlaskTurn);
        if (TryLoadHeldGlb(PowderHornGlbPath, OffHandPowderHornTurn) is { } powderHorn)
            offHandItems["powder_horn"] = (powderHorn.Look, OffHandPowderHornOffset, OffHandPowderHornTurn);
        if (TryLoadHeldGlb(PowderFlaskGlbPath, OffHandPowderFlaskTurn) is { } powderFlask)
            offHandItems["powder_flask"] = (powderFlask.Look, OffHandPowderFlaskOffset, OffHandPowderFlaskTurn);
        if (TryLoadHeldGlb(CapPouchGlbPath, OffHandCapPouchTurn) is { } capPouch)
            offHandItems["cap_pouch"] = (capPouch.Look, OffHandCapPouchOffset, OffHandCapPouchTurn);
        if (TryLoadHeldGlb(BulletMoldGlbPath, OffHandBulletMoldTurn) is { } bulletMold)
            offHandItems["bullet_mold"] = (bulletMold.Look, OffHandBulletMoldOffset, OffHandBulletMoldTurn);
        if (TryLoadHeldGlb(CartridgeBoxGlbPath, OffHandCartridgeBoxTurn) is { } cartridgeBox)
            offHandItems["cartridge_box"] = (cartridgeBox.Look, OffHandCartridgeBoxOffset, OffHandCartridgeBoxTurn);
        if (TryLoadHeldGlb(TinCanteenGlbPath, OffHandTinCanteenTurn) is { } tinCanteen)
            offHandItems["tin_canteen"] = (tinCanteen.Look, OffHandTinCanteenOffset, OffHandTinCanteenTurn);
        if (TryLoadHeldGlb(TinderboxGlbPath, OffHandTinderboxTurn) is { } tinderbox)
            offHandItems["tinderbox"] = (tinderbox.Look, OffHandTinderboxOffset, OffHandTinderboxTurn);
        if (TryLoadHeldGlb(PocketWatchGlbPath, OffHandPocketWatchTurn) is { } pocketWatch)
            offHandItems["pocket_watch"] = (pocketWatch.Look, OffHandPocketWatchOffset, OffHandPocketWatchTurn);
        if (TryLoadHeldGlb(MapCaseGlbPath, OffHandMapCaseTurn) is { } mapCase)
            offHandItems["map_case"] = (mapCase.Look, OffHandMapCaseOffset, OffHandMapCaseTurn);
        if (TryLoadHeldGlb(FishingCreelGlbPath, OffHandFishingCreelTurn) is { } fishingCreel)
            offHandItems["fishing_creel"] = (fishingCreel.Look, OffHandFishingCreelOffset, OffHandFishingCreelTurn);
        if (TryLoadHeldGlb(ApothecaryBottleGlbPath, OffHandApothecaryBottleTurn) is { } apothecaryBottle)
            offHandItems["apothecary_bottle"] = (apothecaryBottle.Look, OffHandApothecaryBottleOffset, OffHandApothecaryBottleTurn);
        if (TryLoadHeldGlb(MedicalRollGlbPath, OffHandMedicalRollTurn) is { } medicalRoll)
            offHandItems["medical_roll"] = (medicalRoll.Look, OffHandMedicalRollOffset, OffHandMedicalRollTurn);
        if (TryLoadHeldGlb(TinCoffeePotGlbPath, OffHandTinCoffeePotTurn) is { } tinCoffeePot)
            offHandItems["tin_coffee_pot"] = (tinCoffeePot.Look, OffHandTinCoffeePotOffset, OffHandTinCoffeePotTurn);
        if (TryLoadHeldGlb(RationPackGlbPath, OffHandRationPackTurn) is { } rationPack)
            offHandItems["ration_pack"] = (rationPack.Look, OffHandRationPackOffset, OffHandRationPackTurn);
        if (TryLoadHeldGlb(StraightRazorGlbPath, OffHandStraightRazorTurn) is { } straightRazor)
            offHandItems["straight_razor"] = (straightRazor.Look, OffHandStraightRazorOffset, OffHandStraightRazorTurn);
    }

    private (MeshResource? Mesh, Appearance Look, Vector3 GripOffset, Quaternion LocalTurn, HeldSocket? Socket)? TryLoadHeldGlb(
        string contentPath,
        Quaternion? turnOverride = null,
        Vector3? gripOffset = null)
    {
        try
        {
            using ContentReference reference = engine.Content.OpenReference(new(contentPath));
            RenderResource source = engine.Animation.OpenAnimatedMeshFromContent(new(reference));
            glbSources.Add(source);
            Appearance look = engine.Animation.CreateAnimatedMeshAppearance(new(source));
            var socket = TryLoadWeaponRigSocket(contentPath);
            return (null, look, gripOffset ?? Vector3.Zero, turnOverride ?? CanonicalHeldTurn, socket);
        }
        catch (EngineCallException ex)
        {
            glbProblem ??= $"{contentPath}: {ex.Message}";
            return null;
        }
    }

    private HeldSocket? TryLoadWeaponRigSocket(string glbContentPath)
    {
        if (!glbContentPath.StartsWith("held/", StringComparison.OrdinalIgnoreCase)
            || !glbContentPath.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            return null;

        string stem = glbContentPath["held/".Length..^".glb".Length];
        string rigPath = $"held/rigs/{stem}.weapon-rig.json";
        try
        {
            string json = content.ReadText(rigPath);
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("socket", out JsonElement sockEl))
                return null;
            if (!sockEl.TryGetProperty("position", out JsonElement posEl) || posEl.GetArrayLength() != 3)
                return null;
            if (!sockEl.TryGetProperty("quaternion", out JsonElement quatEl) || quatEl.GetArrayLength() != 4)
                return null;

            string handBone = root.TryGetProperty("handBone", out JsonElement hbEl) && hbEl.GetString() is string hb && hb.Length > 0
                ? hb
                : "hand_r";
            Vector3 pos = new(posEl[0].GetSingle(), posEl[1].GetSingle(), posEl[2].GetSingle());
            Quaternion quat = Quaternion.Normalize(new Quaternion(
                quatEl[0].GetSingle(),
                quatEl[1].GetSingle(),
                quatEl[2].GetSingle(),
                quatEl[3].GetSingle()));
            // First-person weapons are drawn larger than life (build_weapon_rigs.py sets the size per weapon).
            float scale = sockEl.TryGetProperty("scale", out JsonElement scaleEl) ? scaleEl.GetSingle() : 1f;
            return new HeldSocket(handBone, new Transform(pos, quat, new Vector3(scale)), stem);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private (MeshResource Mesh, Appearance Look, Vector3 GripOffset, Quaternion LocalTurn, HeldSocket? Socket) BuildFrontierBlade()
    {
        List<Vector3> pos = [];
        List<Vector3> norm = [];
        List<Vector2> uv = [];
        List<Color> col = [];
        List<uint> metalIdx = [];
        List<uint> woodIdx = [];

        // Leather-wrapped grip around origin (z = -0.07..+0.08)
        AppendBox(new Vector3(0f, 0f, 0.005f), new Vector3(0.022f, 0.028f, 0.15f), LeatherColor, pos, norm, uv, col, woodIdx);
        // Brass pommel cap (+Z end)
        AppendBox(new Vector3(0f, 0f, 0.092f), new Vector3(0.030f, 0.036f, 0.028f), BrassColor, pos, norm, uv, col, metalIdx);
        // Brass crossguard just ahead of hand (z = -0.080)
        AppendBox(new Vector3(0f, 0f, -0.080f), new Vector3(0.024f, 0.118f, 0.020f), BrassColor, pos, norm, uv, col, metalIdx);
        // Main steel blade extending forward (-Z)
        AppendBox(new Vector3(0f, 0.003f, -0.32f), new Vector3(0.009f, 0.034f, 0.46f), SteelColor, pos, norm, uv, col, metalIdx);
        // Tapered steel point (-Z tip)
        AppendBox(new Vector3(0f, 0.005f, -0.59f), new Vector3(0.007f, 0.022f, 0.09f), SteelColor, pos, norm, uv, col, metalIdx);
        AppendBox(new Vector3(0f, 0.006f, -0.65f), new Vector3(0.005f, 0.010f, 0.045f), SteelColor, pos, norm, uv, col, metalIdx);

        return FinalizeWeaponMesh(pos, norm, uv, col, metalIdx, woodIdx, Vector3.Zero, Quaternion.Identity);
    }

    private (MeshResource Mesh, Appearance Look, Vector3 GripOffset, Quaternion LocalTurn, HeldSocket? Socket) BuildCampHatchet()
    {
        List<Vector3> pos = [];
        List<Vector3> norm = [];
        List<Vector2> uv = [];
        List<Color> col = [];
        List<uint> metalIdx = [];
        List<uint> woodIdx = [];

        // Ash wood haft extending forward from hand (z = -0.34..+0.09)
        AppendBox(new Vector3(0f, 0f, -0.125f), new Vector3(0.022f, 0.030f, 0.43f), AshWoodColor, pos, norm, uv, col, woodIdx);
        // Leather grip wrap around hand
        AppendBox(new Vector3(0f, 0f, 0.005f), new Vector3(0.026f, 0.034f, 0.13f), LeatherColor, pos, norm, uv, col, woodIdx);
        // Iron poll & socket at top of haft (z = -0.32)
        AppendBox(new Vector3(0f, 0.006f, -0.32f), new Vector3(0.032f, 0.056f, 0.072f), DarkIronColor, pos, norm, uv, col, metalIdx);
        // Bearded cutting cheek & gleaming edge extending upward (+Y / cutting plane)
        AppendBox(new Vector3(0f, 0.058f, -0.315f), new Vector3(0.015f, 0.074f, 0.092f), DarkIronColor, pos, norm, uv, col, metalIdx);
        AppendBox(new Vector3(0f, 0.102f, -0.315f), new Vector3(0.006f, 0.030f, 0.106f), SteelColor, pos, norm, uv, col, metalIdx);

        return FinalizeWeaponMesh(pos, norm, uv, col, metalIdx, woodIdx, Vector3.Zero, Quaternion.Identity);
    }

    private (MeshResource Mesh, Appearance Look, Vector3 GripOffset, Quaternion LocalTurn, HeldSocket? Socket) BuildBoarSpear()
    {
        List<Vector3> pos = [];
        List<Vector3> norm = [];
        List<Vector2> uv = [];
        List<Color> col = [];
        List<uint> metalIdx = [];
        List<uint> woodIdx = [];

        // Sleek ash shaft with counterbalance behind hand (+Z) and spearhead framed in view (-Z)
        AppendBox(new Vector3(0f, 0f, -0.16f), new Vector3(0.022f, 0.022f, 0.96f), AshWoodColor, pos, norm, uv, col, woodIdx);
        // Leather wrap at grip
        AppendBox(new Vector3(0f, 0f, 0.0f), new Vector3(0.026f, 0.026f, 0.16f), LeatherColor, pos, norm, uv, col, woodIdx);
        // Iron socket + boar-spear cross-lugs (z = -0.65)
        AppendBox(new Vector3(0f, 0f, -0.65f), new Vector3(0.030f, 0.030f, 0.08f), DarkIronColor, pos, norm, uv, col, metalIdx);
        AppendBox(new Vector3(0f, 0f, -0.675f), new Vector3(0.018f, 0.105f, 0.018f), DarkIronColor, pos, norm, uv, col, metalIdx);
        // Leaf-shaped steel spearhead (-Z)
        AppendBox(new Vector3(0f, 0f, -0.79f), new Vector3(0.009f, 0.042f, 0.17f), SteelColor, pos, norm, uv, col, metalIdx);
        AppendBox(new Vector3(0f, 0f, -0.90f), new Vector3(0.006f, 0.020f, 0.08f), SteelColor, pos, norm, uv, col, metalIdx);

        return FinalizeWeaponMesh(pos, norm, uv, col, metalIdx, woodIdx, Vector3.Zero, Quaternion.Identity);
    }

    private (MeshResource Mesh, Appearance Look, Vector3 GripOffset, Quaternion LocalTurn, HeldSocket? Socket) FinalizeWeaponMesh(
        List<Vector3> pos,
        List<Vector3> norm,
        List<Vector2> uv,
        List<Color> col,
        List<uint> metalIdx,
        List<uint> woodIdx,
        Vector3 gripOffset,
        Quaternion localTurn)
    {
        List<uint> allIndices = new(metalIdx.Count + woodIdx.Count);
        List<MeshGroup> groups = [];
        List<MeshMaterialBinding> bindings = [];

        if (metalIdx.Count > 0)
        {
            uint start = (uint)allIndices.Count;
            allIndices.AddRange(metalIdx);
            groups.Add(new MeshGroup(0, start, (uint)metalIdx.Count));
            bindings.Add(new MeshMaterialBinding(0, metalMaterial!));
        }

        if (woodIdx.Count > 0)
        {
            uint start = (uint)allIndices.Count;
            allIndices.AddRange(woodIdx);
            uint group = (uint)groups.Count;
            groups.Add(new MeshGroup(group, start, (uint)woodIdx.Count));
            bindings.Add(new MeshMaterialBinding(group, woodMaterial!));
        }

        MeshResource mesh = engine.Graphics.CreateMeshResource(new MeshResourceCreateRequest(
            pos.ToArray(), norm.ToArray(), uv.ToArray(), col.ToArray(),
            allIndices.ToArray(), groups.ToArray(), bindings.ToArray()));
        Appearance look = engine.Graphics.CreateMeshAppearance(mesh);
        return (mesh, look, gripOffset, localTurn, null);
    }

    private static void AppendBox(
        Vector3 centre,
        Vector3 size,
        Color color,
        List<Vector3> pos,
        List<Vector3> norm,
        List<Vector2> uv,
        List<Color> col,
        List<uint> idx)
    {
        Vector3 h = size * 0.5f;
        Vector3 p000 = centre + new Vector3(-h.X, -h.Y, -h.Z);
        Vector3 p100 = centre + new Vector3(+h.X, -h.Y, -h.Z);
        Vector3 p110 = centre + new Vector3(+h.X, +h.Y, -h.Z);
        Vector3 p010 = centre + new Vector3(-h.X, +h.Y, -h.Z);
        Vector3 p001 = centre + new Vector3(-h.X, -h.Y, +h.Z);
        Vector3 p101 = centre + new Vector3(+h.X, -h.Y, +h.Z);
        Vector3 p111 = centre + new Vector3(+h.X, +h.Y, +h.Z);
        Vector3 p011 = centre + new Vector3(-h.X, +h.Y, +h.Z);

        AddFace(p011, p010, p110, p111, Vector3.UnitY, color, pos, norm, uv, col, idx);   // +Y
        AddFace(p000, p001, p101, p100, -Vector3.UnitY, color, pos, norm, uv, col, idx);  // -Y
        AddFace(p100, p101, p111, p110, Vector3.UnitX, color, pos, norm, uv, col, idx);   // +X
        AddFace(p001, p000, p010, p011, -Vector3.UnitX, color, pos, norm, uv, col, idx);  // -X
        AddFace(p001, p011, p111, p101, Vector3.UnitZ, color, pos, norm, uv, col, idx);   // +Z
        AddFace(p100, p110, p010, p000, -Vector3.UnitZ, color, pos, norm, uv, col, idx);  // -Z
    }

    private static void AddFace(
        Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, Color color,
        List<Vector3> pos, List<Vector3> norm, List<Vector2> uv, List<Color> col, List<uint> idx)
    {
        uint o = (uint)pos.Count;
        pos.Add(a); pos.Add(b); pos.Add(c); pos.Add(d);
        norm.Add(n); norm.Add(n); norm.Add(n); norm.Add(n);
        uv.Add(new Vector2(0, 0)); uv.Add(new Vector2(0, 1)); uv.Add(new Vector2(1, 1)); uv.Add(new Vector2(1, 0));
        col.Add(color); col.Add(color); col.Add(color); col.Add(color);
        idx.Add(o); idx.Add(o + 1); idx.Add(o + 2);
        idx.Add(o); idx.Add(o + 2); idx.Add(o + 3);
    }
}

internal sealed class FirstPersonVector3Json : JsonConverter<Vector3>
{
    public override Vector3 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("Expected [x, y, z] array.");
        Span<float> xyz = stackalloc float[3];
        int count = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.Number || count == 3 || !reader.TryGetSingle(out float v))
                throw new JsonException("Expected three finite numbers.");
            xyz[count++] = v;
        }
        return count == 3 ? new Vector3(xyz[0], xyz[1], xyz[2]) : throw new JsonException("Expected three numbers.");
    }

    public override void Write(Utf8JsonWriter writer, Vector3 value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteNumberValue(value.Z);
        writer.WriteEndArray();
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    Converters = [typeof(FirstPersonVector3Json)],
    RespectRequiredConstructorParameters = true,
    RespectNullableAnnotations = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ArmRig))]
internal sealed partial class FirstPersonRigJson : JsonSerializerContext;
