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

/// <summary>Rig-agnostic held prop selection before resolving onto a specific skeleton's hand joint and <see cref="MotionBankHandFrame"/>.</summary>
internal readonly record struct PersonHeldPropSpec(
    string ContentPath,
    HeldPropGripKind Grip);

/// <summary>Resolved hand-attached prop assignment for one town resident.</summary>
internal readonly record struct PersonHeldPropBinding(
    string ContentPath,
    string JointName,
    Transform LocalTransform);

/// <summary>
/// Shared catalog and lazy GLB loader for attaching Wandering Years' canonical <c>content/game/held/*.glb</c>
/// tools, blades, and off-hand utilities onto both canonical <c>ue5-core-82</c> fitted civilians (<c>hand_r</c>/<c>hand_l</c>,
/// oriented via <see cref="MotionBankArm.HandFrame"/>) and legacy <c>mixamo-22</c> Parahuman townsfolk
/// (<c>mixamorig:RightHand</c>/<c>LeftHand</c>) via <see cref="MotionBankHandFrame"/> and Engine <see cref="MeshJointAttachment"/>,
/// with zero per-step allocations (#13421).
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
    // Expressed in anatomical (ThumbSide, Fingers, Palm) coordinates so TransformForGrip works across ue5-core-82,
    // fp-view-68, mpfb-123, and mixamo-22 rigs without hardcoding bone-local axes.
    private static readonly Vector3 AnatomicalRightPalmOffset = new(0.016f, 0.088f, 0.018f);
    private static readonly Vector3 AnatomicalLeftPalmOffset = new(0.032f, 0.092f, -0.018f);

    // Right-hand tool/blade carried naturally forward-down: business end (+Y_prop) along +ThumbSide, edge (+Z_prop) along +Fingers.
    private static readonly Vector3 AnatomicalRightToolUp = Vector3.UnitX;
    private static readonly Vector3 AnatomicalRightToolForward = Vector3.UnitY;

    // Right-hand walking staff / spear angled forward-up and slightly outward so the shaft clears the shoulder and coat sleeve.
    private static readonly Vector3 AnatomicalRightStaffUp = Vector3.Normalize(new Vector3(0.74f, -0.62f, -0.26f));
    private static readonly Vector3 AnatomicalRightStaffForward = Vector3.Normalize(new Vector3(0.62f, 0.74f, 0f));

    // Left-hand utility (bullseye lantern / pitch torch) held forward-up and slightly outward clear of the forearm and coat sleeve.
    private static readonly Vector3 AnatomicalLeftUtilityUp = Vector3.Normalize(new Vector3(0.78f, -0.58f, -0.24f));
    private static readonly Vector3 AnatomicalLeftUtilityForward = Vector3.Normalize(new Vector3(0.58f, 0.78f, 0f));

    // Precomputed legacy Mixamo transforms (zero allocations on repeat lookups).
    private static readonly Transform MixamoRightToolTransform = TransformForGrip(HeldPropGripKind.RightTool, MixamoRightHandFrame);
    private static readonly Transform MixamoRightStaffTransform = TransformForGrip(HeldPropGripKind.RightStaff, MixamoRightHandFrame);
    private static readonly Transform MixamoLeftUtilityTransform = TransformForGrip(HeldPropGripKind.LeftUtility, MixamoLeftHandFrame);

    private readonly IEngineContext engine;
    private readonly Dictionary<string, (RenderResource Source, Appearance Look)> loaded = new(StringComparer.Ordinal);
    private readonly HashSet<string> unavailable = new(StringComparer.Ordinal);
    private bool disposed;

    internal PersonHeldProps(IEngineContext engine)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    /// <summary>
    /// Computes the hand-bone-local prop <see cref="Transform"/> for <paramref name="grip"/> in any skeleton's
    /// <see cref="MotionBankHandFrame"/> (canonical <c>ue5-core-82</c>, <c>fp-view-68</c>, <c>mpfb-123</c>, or legacy
    /// <c>mixamo-22</c>). Pure value-type math, zero heap allocations.
    /// </summary>
    internal static Transform TransformForGrip(HeldPropGripKind grip, in MotionBankHandFrame handFrame)
    {
        (Vector3 anatOffset, Vector3 anatUp, Vector3 anatForward) = grip switch
        {
            HeldPropGripKind.RightTool => (AnatomicalRightPalmOffset, AnatomicalRightToolUp, AnatomicalRightToolForward),
            HeldPropGripKind.RightStaff => (AnatomicalRightPalmOffset, AnatomicalRightStaffUp, AnatomicalRightStaffForward),
            _ => (AnatomicalLeftPalmOffset, AnatomicalLeftUtilityUp, AnatomicalLeftUtilityForward),
        };

        Vector3 offset = handFrame.ToBoneLocal(anatOffset);
        Vector3 up = handFrame.ToBoneLocal(anatUp);
        Vector3 forwardHint = handFrame.ToBoneLocal(anatForward);
        Quaternion rot = BuildFromUpAndForward(up, forwardHint);
        return new Transform(offset, rot, Vector3.One);
    }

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
            HeldPropGripKind.RightTool => new(spec.ContentPath, RightHandJoint, MixamoRightToolTransform),
            HeldPropGripKind.RightStaff => new(spec.ContentPath, RightHandJoint, MixamoRightStaffTransform),
            _ => new(spec.ContentPath, LeftHandJoint, MixamoLeftUtilityTransform),
        };
    }

    /// <summary>
    /// Resolves a rig-agnostic held prop binding for <paramref name="person"/> using the skeleton's
    /// <see cref="MotionBankRigMap"/> (<see cref="MotionBankArm.HandFrame"/> on canonical <c>ue5-core-82</c> rigs),
    /// falling back cleanly to the legacy <c>mixamo-22</c> anatomical frame when finger landmarks are absent (#13421).
    /// </summary>
    internal static PersonHeldPropBinding? AssignForRig(PersonRecord person, MotionBankRigMap? rig)
    {
        if (SelectSpec(person) is not PersonHeldPropSpec spec)
            return null;

        return ResolveBinding(spec, rig);
    }

    /// <summary>Resolves one <see cref="PersonHeldPropSpec"/> onto a rig's <see cref="MotionBankHandFrame"/> with zero allocations.</summary>
    internal static PersonHeldPropBinding ResolveBinding(in PersonHeldPropSpec spec, MotionBankRigMap? rig)
    {
        bool isRight = spec.Grip is HeldPropGripKind.RightTool or HeldPropGripKind.RightStaff;
        if (rig is not null)
        {
            MotionBankArm? arm = isRight ? rig.RightArm : rig.LeftArm;
            if (arm is { HandFrame: { } frame })
            {
                string jointName = isRight ? Ue5RightHandJoint : Ue5LeftHandJoint;
                return new PersonHeldPropBinding(spec.ContentPath, jointName, TransformForGrip(spec.Grip, frame));
            }
        }

        return spec.Grip switch
        {
            HeldPropGripKind.RightTool => new(spec.ContentPath, RightHandJoint, MixamoRightToolTransform),
            HeldPropGripKind.RightStaff => new(spec.ContentPath, RightHandJoint, MixamoRightStaffTransform),
            _ => new(spec.ContentPath, LeftHandJoint, MixamoLeftUtilityTransform),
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

    /// <summary>Builds a right-handed orthonormal rotation mapping prop +Y to <paramref name="up"/> and prop +Z toward <paramref name="forwardHint"/>.</summary>
    private static Quaternion BuildFromUpAndForward(Vector3 up, Vector3 forwardHint)
    {
        Vector3 yCol = Vector3.Normalize(up);
        Vector3 xCol = Vector3.Normalize(Vector3.Cross(yCol, forwardHint));
        Vector3 zCol = Vector3.Normalize(Vector3.Cross(xCol, yCol));
        return BasisRotation(xCol, yCol, zCol);
    }

    /// <summary>Converts a right-handed orthonormal column basis (local X, Y, Z expressed in joint space) to a unit quaternion.</summary>
    private static Quaternion BasisRotation(Vector3 xCol, Vector3 yCol, Vector3 zCol)
    {
        // System.Numerics Matrix4x4 is row-vector (v' = v * M), so rows hold the destination basis images of +X, +Y, +Z.
        Matrix4x4 m = new(
            xCol.X, xCol.Y, xCol.Z, 0f,
            yCol.X, yCol.Y, yCol.Z, 0f,
            zCol.X, zCol.Y, zCol.Z, 0f,
            0f, 0f, 0f, 1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }
}
