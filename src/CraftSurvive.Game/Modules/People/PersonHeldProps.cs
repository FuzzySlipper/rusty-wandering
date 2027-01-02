using System.Numerics;
using Rusty.Engine;
using RustyWorlds.Presentation;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Anatomical grip posture for a held tool, staff, or off-hand utility (#13421).</summary>
internal enum HeldPropGripKind
{
    RightTool,
    RightStaff,
    LeftUtility,
}

/// <summary>Multi-stance grip posture blended smoothly via <see cref="HeldProp.SwitchGrip"/> (#13441).</summary>
internal enum HeldPropStance
{
    Carry,
    Work,
    Ready,
}

/// <summary>Rig-agnostic held prop selection before resolving onto a specific skeleton's hand joint and <see cref="MotionBankHandFrame"/>.</summary>
internal readonly record struct PersonHeldPropSpec(
    string ContentPath,
    HeldPropGripKind Grip);

/// <summary>Resolved hand-attached prop assignment with precomputed multi-stance <see cref="PropGrip"/> targets for one town resident (#13421, #13441).</summary>
internal readonly record struct PersonHeldPropBinding(
    string ContentPath,
    HeldPropGripKind GripKind,
    PropGrip CarryGrip,
    PropGrip WorkGrip,
    PropGrip ReadyGrip)
{
    internal string JointName => CarryGrip.Joint;
    internal Transform LocalTransform => CarryGrip.LocalTransform;

    internal PropGrip GripForStance(HeldPropStance stance) => stance switch
    {
        HeldPropStance.Work => WorkGrip,
        HeldPropStance.Ready => ReadyGrip,
        _ => CarryGrip,
    };
}

/// <summary>
/// Shared catalog and lazy GLB loader for attaching Wandering Years' canonical <c>content/game/held/*.glb</c>
/// tools, blades, and off-hand utilities onto both canonical <c>ue5-core-82</c> fitted civilians (<c>hand_r</c>/<c>hand_l</c>,
/// oriented via <see cref="MotionBankArm.HandFrame"/>) and legacy <c>mixamo-22</c> Parahuman townsfolk
/// (<c>mixamorig:RightHand</c>/<c>LeftHand</c>) via <see cref="PropGrip"/>, <see cref="HeldProp"/>, and
/// <see cref="PropAttachment"/> (<see cref="MeshJointAttachment"/>), with zero per-step allocations (#13421, #13441).
/// </summary>
internal sealed class PersonHeldProps : IDisposable
{
    internal const string RightHandJoint = "mixamorig:RightHand";
    internal const string LeftHandJoint = "mixamorig:LeftHand";
    internal static readonly string Ue5RightHandJoint = Ue5HumanoidRig.RightArm.End;
    internal static readonly string Ue5LeftHandJoint = Ue5HumanoidRig.LeftArm.End;

    // Measured from content/game/people/parahuman/townsfolk.clips.glb (mixamo-22):
    //   RightHand: +X = ThumbSide (forward), +Y = Fingers (wrist->fingertips), +Z = Palm (inward); Cross(ThumbSide, Fingers) == Palm.
    //   LeftHand : -X = ThumbSide (forward), +Y = Fingers (wrist->fingertips), +Z = Palm (inward); Cross(Fingers, ThumbSide) == Palm.
    internal static readonly MotionBankHandFrame MixamoRightHandFrame = new(
        ThumbSide: Vector3.UnitX,
        Fingers: Vector3.UnitY,
        Palm: Vector3.UnitZ,
        IsRight: true);

    internal static readonly MotionBankHandFrame MixamoLeftHandFrame = new(
        ThumbSide: -Vector3.UnitX,
        Fingers: Vector3.UnitY,
        Palm: Vector3.UnitZ,
        IsRight: false);

    // Canonical sand3d held GLBs: origin = palm center, +Y = business end, +Z = cutting edge / lens forward, +X = right.
    // Expressed in anatomical (ThumbSide, Fingers, Palm) coordinates and resolved via PropGrip.FromHandFrame across
    // ue5-core-82, fp-view-68, mpfb-123, and mixamo-22 rigs without hand-rolled basis/quaternion math.
    private static readonly Vector3 AnatomicalRightPalmOffset = new(0.016f, 0.088f, 0.018f);
    private static readonly Vector3 AnatomicalLeftPalmOffset = new(0.032f, 0.092f, -0.018f);

    // Carry stance (relaxed walking/standing grip):
    private static readonly Vector3 AnatomicalRightToolUp = Vector3.UnitX;
    private static readonly Vector3 AnatomicalRightToolForward = Vector3.UnitY;
    private static readonly Vector3 AnatomicalRightStaffUp = Vector3.Normalize(new Vector3(0.74f, -0.62f, -0.26f));
    private static readonly Vector3 AnatomicalRightStaffForward = Vector3.Normalize(new Vector3(0.62f, 0.74f, 0f));
    private static readonly Vector3 AnatomicalLeftUtilityUp = Vector3.Normalize(new Vector3(0.78f, -0.58f, -0.24f));
    private static readonly Vector3 AnatomicalLeftUtilityForward = Vector3.Normalize(new Vector3(0.58f, 0.78f, 0f));

    // Work stance (active bench/yard tool pitch forward into the work surface, or raised lantern illuminating the task):
    private static readonly Vector3 AnatomicalRightWorkOffset = new(0.022f, 0.092f, 0.022f);
    private static readonly Vector3 AnatomicalRightToolWorkUp = Vector3.Normalize(new Vector3(0.78f, 0.62f, 0.08f));
    private static readonly Vector3 AnatomicalRightToolWorkForward = Vector3.Normalize(new Vector3(-0.62f, 0.78f, 0.06f));
    private static readonly Vector3 AnatomicalRightStaffWorkUp = Vector3.Normalize(new Vector3(0.92f, -0.34f, -0.18f));
    private static readonly Vector3 AnatomicalRightStaffWorkForward = Vector3.Normalize(new Vector3(0.34f, 0.92f, 0f));
    private static readonly Vector3 AnatomicalLeftWorkOffset = new(0.028f, 0.096f, -0.012f);
    private static readonly Vector3 AnatomicalLeftUtilityWorkUp = Vector3.Normalize(new Vector3(0.92f, -0.35f, -0.16f));
    private static readonly Vector3 AnatomicalLeftUtilityWorkForward = Vector3.Normalize(new Vector3(0.35f, 0.92f, 0f));

    // Ready stance (alert/guard/combat posture or raised lantern/greeting):
    private static readonly Vector3 AnatomicalRightReadyOffset = new(0.018f, 0.090f, 0.020f);
    private static readonly Vector3 AnatomicalRightToolReadyUp = Vector3.Normalize(new Vector3(0.74f, -0.64f, -0.20f));
    private static readonly Vector3 AnatomicalRightToolReadyForward = Vector3.Normalize(new Vector3(0.64f, 0.74f, 0.14f));
    private static readonly Vector3 AnatomicalRightStaffReadyUp = Vector3.Normalize(new Vector3(0.56f, -0.80f, -0.22f));
    private static readonly Vector3 AnatomicalRightStaffReadyForward = Vector3.Normalize(new Vector3(0.80f, 0.56f, 0f));
    private static readonly Vector3 AnatomicalLeftReadyOffset = new(0.036f, 0.094f, -0.022f);
    private static readonly Vector3 AnatomicalLeftUtilityReadyUp = Vector3.Normalize(new Vector3(0.62f, -0.76f, -0.18f));
    private static readonly Vector3 AnatomicalLeftUtilityReadyForward = Vector3.Normalize(new Vector3(0.76f, 0.62f, 0f));

    // Precomputed legacy Mixamo PropGrips (zero allocations on repeat lookups).
    private static readonly PropGrip MixamoRightToolCarry = GripFor(HeldPropGripKind.RightTool, MixamoRightHandFrame, HeldPropStance.Carry, RightHandJoint);
    private static readonly PropGrip MixamoRightToolWork = GripFor(HeldPropGripKind.RightTool, MixamoRightHandFrame, HeldPropStance.Work, RightHandJoint);
    private static readonly PropGrip MixamoRightToolReady = GripFor(HeldPropGripKind.RightTool, MixamoRightHandFrame, HeldPropStance.Ready, RightHandJoint);
    private static readonly PropGrip MixamoRightStaffCarry = GripFor(HeldPropGripKind.RightStaff, MixamoRightHandFrame, HeldPropStance.Carry, RightHandJoint);
    private static readonly PropGrip MixamoRightStaffWork = GripFor(HeldPropGripKind.RightStaff, MixamoRightHandFrame, HeldPropStance.Work, RightHandJoint);
    private static readonly PropGrip MixamoRightStaffReady = GripFor(HeldPropGripKind.RightStaff, MixamoRightHandFrame, HeldPropStance.Ready, RightHandJoint);
    private static readonly PropGrip MixamoLeftUtilityCarry = GripFor(HeldPropGripKind.LeftUtility, MixamoLeftHandFrame, HeldPropStance.Carry, LeftHandJoint);
    private static readonly PropGrip MixamoLeftUtilityWork = GripFor(HeldPropGripKind.LeftUtility, MixamoLeftHandFrame, HeldPropStance.Work, LeftHandJoint);
    private static readonly PropGrip MixamoLeftUtilityReady = GripFor(HeldPropGripKind.LeftUtility, MixamoLeftHandFrame, HeldPropStance.Ready, LeftHandJoint);

    private readonly IEngineContext engine;
    private readonly Dictionary<string, (RenderResource Source, Appearance Look)> loaded = new(StringComparer.Ordinal);
    private readonly HashSet<string> unavailable = new(StringComparer.Ordinal);
    private bool disposed;

    internal PersonHeldProps(IEngineContext engine)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    /// <summary>Maps a semantic <see cref="CivilianMotionState"/> to its held-prop grip stance for <see cref="HeldProp.SwitchGrip"/> (#13441).</summary>
    internal static HeldPropStance StanceForMotionState(CivilianMotionState state) => state switch
    {
        CivilianMotionState.Working => HeldPropStance.Work,
        CivilianMotionState.CombatStrike or CivilianMotionState.Sheltering or CivilianMotionState.Greeting => HeldPropStance.Ready,
        _ => HeldPropStance.Carry,
    };

    /// <summary>
    /// Computes the rig-agnostic <see cref="PropGrip"/> for <paramref name="grip"/> and <paramref name="stance"/> in any
    /// skeleton's <see cref="MotionBankHandFrame"/> via <see cref="PropGrip.FromHandFrame"/> with zero heap allocations (#13441).
    /// </summary>
    internal static PropGrip GripFor(
        HeldPropGripKind grip,
        in MotionBankHandFrame handFrame,
        HeldPropStance stance = HeldPropStance.Carry,
        string? joint = null)
    {
        (Vector3 anatOffset, Vector3 anatUp, Vector3 anatForward) = (grip, stance) switch
        {
            (HeldPropGripKind.RightTool, HeldPropStance.Work) => (AnatomicalRightWorkOffset, AnatomicalRightToolWorkUp, AnatomicalRightToolWorkForward),
            (HeldPropGripKind.RightTool, HeldPropStance.Ready) => (AnatomicalRightReadyOffset, AnatomicalRightToolReadyUp, AnatomicalRightToolReadyForward),
            (HeldPropGripKind.RightTool, _) => (AnatomicalRightPalmOffset, AnatomicalRightToolUp, AnatomicalRightToolForward),

            (HeldPropGripKind.RightStaff, HeldPropStance.Work) => (AnatomicalRightWorkOffset, AnatomicalRightStaffWorkUp, AnatomicalRightStaffWorkForward),
            (HeldPropGripKind.RightStaff, HeldPropStance.Ready) => (AnatomicalRightReadyOffset, AnatomicalRightStaffReadyUp, AnatomicalRightStaffReadyForward),
            (HeldPropGripKind.RightStaff, _) => (AnatomicalRightPalmOffset, AnatomicalRightStaffUp, AnatomicalRightStaffForward),

            (_, HeldPropStance.Work) => (AnatomicalLeftWorkOffset, AnatomicalLeftUtilityWorkUp, AnatomicalLeftUtilityWorkForward),
            (_, HeldPropStance.Ready) => (AnatomicalLeftReadyOffset, AnatomicalLeftUtilityReadyUp, AnatomicalLeftUtilityReadyForward),
            _ => (AnatomicalLeftPalmOffset, AnatomicalLeftUtilityUp, AnatomicalLeftUtilityForward),
        };

        return PropGrip.FromHandFrame(handFrame, anatOffset, anatUp, anatForward, scale: 1f, joint: joint);
    }

    /// <summary>
    /// Computes the hand-bone-local Carry prop <see cref="Transform"/> for <paramref name="grip"/> in any skeleton's
    /// <see cref="MotionBankHandFrame"/> via <see cref="PropGrip.FromHandFrame"/>. Pure value-type math, zero heap allocations.
    /// </summary>
    internal static Transform TransformForGrip(HeldPropGripKind grip, in MotionBankHandFrame handFrame) =>
        GripFor(grip, handFrame, HeldPropStance.Carry).LocalTransform;

    /// <summary>Deterministically selects the role-appropriate held prop asset and grip posture for an adult resident.</summary>
    internal static PersonHeldPropSpec? SelectSpec(PersonRecord person)
    {
        if (person.AgeBand == PersonAgeBand.Child)
            return null;

        ulong h = person.RecipeSeed ^ 0x9E37_79B9_7F4A_7C15UL;
        h ^= h >> 30;
        h *= 0xBF58_476D_1CE4_E5B9UL;
        h ^= h >> 27;

        return person.RoleId switch
        {
            "carpenter" => (h % 3UL) switch
            {
                0UL => new("held/carpenters_handsaw.glb", HeldPropGripKind.RightTool),
                1UL => new("held/camp_hatchet.glb", HeldPropGripKind.RightTool),
                _ => new("held/wood_maul.glb", HeldPropGripKind.RightTool),
            },
            "millwright" => (h % 3UL) switch
            {
                0UL => new("held/blacksmith_hammer.glb", HeldPropGripKind.RightTool),
                1UL => new("held/wood_maul.glb", HeldPropGripKind.RightTool),
                _ => new("held/camp_hatchet.glb", HeldPropGripKind.RightTool),
            },
            "crofter" or "gardener" => (h % 4UL) switch
            {
                0UL => new("held/woodsman_billhook.glb", HeldPropGripKind.RightTool),
                1UL => new("held/felling_axe.glb", HeldPropGripKind.RightTool),
                2UL => new("held/trench_mattock.glb", HeldPropGripKind.RightTool),
                _ => new("held/trench_spade.glb", HeldPropGripKind.RightTool),
            },
            "labourer" => (h % 6UL) switch
            {
                0UL => new("held/miners_pickaxe.glb", HeldPropGripKind.RightTool),
                1UL => new("held/geologists_rock_pick.glb", HeldPropGripKind.RightTool),
                2UL => new("held/blacksmith_hammer.glb", HeldPropGripKind.RightTool),
                3UL => new("held/iron_crowbar.glb", HeldPropGripKind.RightTool),
                4UL => new("held/trench_mattock.glb", HeldPropGripKind.RightTool),
                _ => new("held/trench_spade.glb", HeldPropGripKind.RightTool),
            },
            "dockhand" => (h % 9UL) switch
            {
                0UL => new("held/naval_cutlass_1841.glb", HeldPropGripKind.RightTool),
                1UL => new("held/bullseye_lantern.glb", HeldPropGripKind.LeftUtility),
                2UL => new("held/sailors_dirk.glb", HeldPropGripKind.RightTool),
                3UL => new("held/iron_crowbar.glb", HeldPropGripKind.RightTool),
                4UL => new("held/brass_spyglass.glb", HeldPropGripKind.LeftUtility),
                5UL => new("held/percussion_pistol.glb", HeldPropGripKind.RightTool),
                6UL => new("held/brass_blunderbuss.glb", HeldPropGripKind.RightTool),
                7UL => new("held/fishing_creel.glb", HeldPropGripKind.LeftUtility),
                _ => new("held/harbour_gaff.glb", HeldPropGripKind.RightStaff),
            },
            "traveller" => (h % 29UL) switch
            {
                0UL => new("held/alpenstock.glb", HeldPropGripKind.RightStaff),
                1UL => new("held/boar_spear.glb", HeldPropGripKind.RightStaff),
                2UL => new("held/cavalry_sabre_1840.glb", HeldPropGripKind.RightTool),
                3UL => new("held/brass_spyglass.glb", HeldPropGripKind.LeftUtility),
                4UL => new("held/pocket_compass.glb", HeldPropGripKind.LeftUtility),
                5UL => new("held/brass_oil_flask.glb", HeldPropGripKind.LeftUtility),
                6UL => new("held/flintlock_pistol.glb", HeldPropGripKind.RightTool),
                7UL => new("held/percussion_rifle.glb", HeldPropGripKind.RightTool),
                8UL => new("held/flintlock_musket.glb", HeldPropGripKind.RightTool),
                9UL => new("held/double_barrel_fowler.glb", HeldPropGripKind.RightTool),
                10UL => new("held/percussion_revolver.glb", HeldPropGripKind.RightTool),
                11UL => new("held/rifled_musket.glb", HeldPropGripKind.RightTool),
                12UL => new("held/military_rifle.glb", HeldPropGripKind.RightTool),
                13UL => new("held/cavalry_carbine.glb", HeldPropGripKind.RightTool),
                14UL => new("held/kentucky_rifle.glb", HeldPropGripKind.RightTool),
                15UL => new("held/dragoon_revolver.glb", HeldPropGripKind.RightTool),
                16UL => new("held/coach_gun.glb", HeldPropGripKind.RightTool),
                17UL => new("held/breech_carbine.glb", HeldPropGripKind.RightTool),
                18UL => new("held/revolving_rifle.glb", HeldPropGripKind.RightTool),
                19UL => new("held/powder_horn.glb", HeldPropGripKind.LeftUtility),
                20UL => new("held/powder_flask.glb", HeldPropGripKind.LeftUtility),
                21UL => new("held/cap_pouch.glb", HeldPropGripKind.LeftUtility),
                22UL => new("held/cartridge_box.glb", HeldPropGripKind.LeftUtility),
                23UL => new("held/tin_canteen.glb", HeldPropGripKind.LeftUtility),
                24UL => new("held/tinderbox.glb", HeldPropGripKind.LeftUtility),
                25UL => new("held/map_case.glb", HeldPropGripKind.LeftUtility),
                26UL => new("held/medical_roll.glb", HeldPropGripKind.LeftUtility),
                27UL => new("held/ration_pack.glb", HeldPropGripKind.LeftUtility),
                _ => new("held/tin_coffee_pot.glb", HeldPropGripKind.LeftUtility),
            },
            "butcher" => new("held/bowie_knife.glb", HeldPropGripKind.RightTool),
            "keeper" or "reckoner" or "trader" or "provisioner" or "innkeeper" => (h % 16UL) switch
            {
                0UL => new("held/bullseye_lantern.glb", HeldPropGripKind.LeftUtility),
                1UL => new("held/pitch_torch.glb", HeldPropGripKind.LeftUtility),
                2UL => new("held/officer_spadroon.glb", HeldPropGripKind.RightTool),
                3UL => new("held/brass_spyglass.glb", HeldPropGripKind.LeftUtility),
                4UL => new("held/pocket_compass.glb", HeldPropGripKind.LeftUtility),
                5UL => new("held/brass_oil_flask.glb", HeldPropGripKind.LeftUtility),
                6UL => new("held/pepperbox_revolver.glb", HeldPropGripKind.RightTool),
                7UL => new("held/pocket_derringer.glb", HeldPropGripKind.RightTool),
                8UL => new("held/dueling_pistol.glb", HeldPropGripKind.RightTool),
                9UL => new("held/bullet_mold.glb", HeldPropGripKind.LeftUtility),
                10UL => new("held/pocket_watch.glb", HeldPropGripKind.LeftUtility),
                11UL => new("held/map_case.glb", HeldPropGripKind.LeftUtility),
                12UL => new("held/apothecary_bottle.glb", HeldPropGripKind.LeftUtility),
                13UL => new("held/tin_coffee_pot.glb", HeldPropGripKind.LeftUtility),
                14UL => new("held/straight_razor.glb", HeldPropGripKind.RightTool),
                _ => null,
            },
            "townsfolk" or "tavern-hand" => (h % 8UL) switch
            {
                0UL => new("held/bullseye_lantern.glb", HeldPropGripKind.LeftUtility),
                1UL => new("held/alpenstock.glb", HeldPropGripKind.RightStaff),
                2UL => new("held/fishing_creel.glb", HeldPropGripKind.LeftUtility),
                3UL => new("held/tin_coffee_pot.glb", HeldPropGripKind.LeftUtility),
                4UL => new("held/ration_pack.glb", HeldPropGripKind.LeftUtility),
                _ => null,
            },
            _ => null,
        };
    }

    /// <summary>Deterministically assigns a role-appropriate held prop (or null) for a legacy Mixamo-22 adult resident.</summary>
    internal static PersonHeldPropBinding? AssignFor(PersonRecord person)
    {
        if (SelectSpec(person) is not PersonHeldPropSpec spec)
            return null;

        return spec.Grip switch
        {
            HeldPropGripKind.RightTool => new(spec.ContentPath, spec.Grip, MixamoRightToolCarry, MixamoRightToolWork, MixamoRightToolReady),
            HeldPropGripKind.RightStaff => new(spec.ContentPath, spec.Grip, MixamoRightStaffCarry, MixamoRightStaffWork, MixamoRightStaffReady),
            _ => new(spec.ContentPath, spec.Grip, MixamoLeftUtilityCarry, MixamoLeftUtilityWork, MixamoLeftUtilityReady),
        };
    }

    /// <summary>
    /// Resolves a rig-agnostic held prop binding for <paramref name="person"/> using the skeleton's
    /// <see cref="MotionBankRigMap"/> (<see cref="MotionBankArm.HandFrame"/> on canonical <c>ue5-core-82</c> rigs),
    /// falling back cleanly to the legacy <c>mixamo-22</c> anatomical frame when finger landmarks are absent (#13421, #13441).
    /// </summary>
    internal static PersonHeldPropBinding? AssignForRig(PersonRecord person, MotionBankRigMap? rig)
    {
        if (SelectSpec(person) is not PersonHeldPropSpec spec)
            return null;

        return ResolveBinding(spec, rig);
    }

    /// <summary>Resolves one <see cref="PersonHeldPropSpec"/> onto a rig's <see cref="MotionBankHandFrame"/> via <see cref="PropGrip.FromHandFrame"/> with zero allocations.</summary>
    internal static PersonHeldPropBinding ResolveBinding(in PersonHeldPropSpec spec, MotionBankRigMap? rig)
    {
        bool isRight = spec.Grip is HeldPropGripKind.RightTool or HeldPropGripKind.RightStaff;
        if (rig is not null)
        {
            MotionBankArm? arm = isRight ? rig.RightArm : rig.LeftArm;
            if (arm is { HandFrame: { } frame })
            {
                string jointName = isRight ? Ue5RightHandJoint : Ue5LeftHandJoint;
                return new PersonHeldPropBinding(
                    spec.ContentPath,
                    spec.Grip,
                    GripFor(spec.Grip, frame, HeldPropStance.Carry, jointName),
                    GripFor(spec.Grip, frame, HeldPropStance.Work, jointName),
                    GripFor(spec.Grip, frame, HeldPropStance.Ready, jointName));
            }
        }

        return spec.Grip switch
        {
            HeldPropGripKind.RightTool => new(spec.ContentPath, spec.Grip, MixamoRightToolCarry, MixamoRightToolWork, MixamoRightToolReady),
            HeldPropGripKind.RightStaff => new(spec.ContentPath, spec.Grip, MixamoRightStaffCarry, MixamoRightStaffWork, MixamoRightStaffReady),
            _ => new(spec.ContentPath, spec.Grip, MixamoLeftUtilityCarry, MixamoLeftUtilityWork, MixamoLeftUtilityReady),
        };
    }

    /// <summary>Loads or returns the shared <see cref="Appearance"/> for a held GLB content path, or null if absent.</summary>
    internal Appearance? TryGetAppearance(string contentPath)
    {
        if (disposed || unavailable.Contains(contentPath))
            return null;
        if (loaded.TryGetValue(contentPath, out var existing))
            return existing.Look;

        try
        {
            using ContentReference reference = engine.Content.OpenReference(new(contentPath));
            RenderResource source = engine.Animation.OpenAnimatedMeshFromContent(new(reference));
            Appearance look = engine.Animation.CreateAnimatedMeshAppearance(new(source));
            loaded[contentPath] = (source, look);
            return look;
        }
        catch (EngineCallException)
        {
            unavailable.Add(contentPath);
            return null;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var entry in loaded.Values)
        {
            entry.Look.Dispose();
            entry.Source.Dispose();
        }
        loaded.Clear();
        unavailable.Clear();
    }
}
