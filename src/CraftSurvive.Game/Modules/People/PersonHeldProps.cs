using System.Numerics;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Resolved hand-attached prop assignment for one town resident.</summary>
internal readonly record struct PersonHeldPropBinding(
    string ContentPath,
    string JointName,
    Transform LocalTransform);

/// <summary>
/// Shared catalog and lazy GLB loader for attaching Wandering Years' canonical <c>content/game/held/*.glb</c>
/// tools, blades, and off-hand utilities onto Parahuman townsfolk (<c>mixamorig:RightHand</c> / <c>LeftHand</c>)
/// via Engine <see cref="MeshJointAttachment"/>, using the exact same assets and canonical grip frame as first-person play.
/// </summary>
internal sealed class PersonHeldProps : IDisposable
{
    internal const string RightHandJoint = "mixamorig:RightHand";
    internal const string LeftHandJoint = "mixamorig:LeftHand";

    // Measured from content/game/people/parahuman/townsfolk.clips.glb (mixamo-22):
    //   RightHand: +Y = wrist->fingertips (down when arm hangs), +X = forward, +Z = palm inward (-Z outward)
    //   LeftHand : +Y = wrist->fingertips (down when arm hangs), +X = backward (-X forward), +Z = palm inward (-Z outward)
    // Canonical sand3d held GLBs: origin = palm center, +Y = business end, +Z = cutting edge / lens forward, +X = right.
    private static readonly Vector3 RightHandPalmOffset = new(0.016f, 0.088f, 0.018f);
    private static readonly Vector3 LeftHandPalmOffset = new(-0.032f, 0.092f, -0.018f);

    // Right-hand tool/blade carried naturally forward-down: +Y_prop -> +X_joint (forward), +Z_prop -> +Y_joint (edge down/out), +X_prop -> +Z_joint.
    private static readonly Quaternion RightHandToolTurn = BasisRotation(
        xCol: Vector3.UnitZ,
        yCol: Vector3.UnitX,
        zCol: Vector3.UnitY);

    // Right-hand walking staff / spear angled forward-up and slightly outward so the shaft clears the shoulder and coat sleeve.
    private static readonly Quaternion RightHandStaffTurn = BuildFromUpAndForward(
        up: Vector3.Normalize(new Vector3(0.74f, -0.62f, -0.26f)),
        forwardHint: Vector3.Normalize(new Vector3(0.62f, 0.74f, 0f)));

    // Left-hand utility (bullseye lantern / pitch torch) held forward-up and slightly outward clear of the forearm and coat sleeve.
    private static readonly Quaternion LeftHandUtilityTurn = BuildFromUpAndForward(
        up: Vector3.Normalize(new Vector3(-0.78f, -0.58f, -0.24f)),
        forwardHint: Vector3.Normalize(new Vector3(-0.58f, 0.78f, 0f)));

    private static readonly Transform RightHandToolTransform = new(RightHandPalmOffset, RightHandToolTurn, Vector3.One);
    private static readonly Transform RightHandStaffTransform = new(RightHandPalmOffset, RightHandStaffTurn, Vector3.One);
    private static readonly Transform LeftHandUtilityTransform = new(LeftHandPalmOffset, LeftHandUtilityTurn, Vector3.One);

    private readonly IEngineContext engine;
    private readonly Dictionary<string, (RenderResource Source, Appearance Look)> loaded = new(StringComparer.Ordinal);
    private readonly HashSet<string> unavailable = new(StringComparer.Ordinal);
    private bool disposed;

    internal PersonHeldProps(IEngineContext engine)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    /// <summary>Deterministically assigns a role-appropriate held prop (or null) for an adult resident.</summary>
    internal static PersonHeldPropBinding? AssignFor(PersonRecord person)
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
                0UL => RightTool("held/carpenters_handsaw.glb"),
                1UL => RightTool("held/camp_hatchet.glb"),
                _ => RightTool("held/wood_maul.glb"),
            },
            "millwright" => (h % 3UL) switch
            {
                0UL => RightTool("held/blacksmith_hammer.glb"),
                1UL => RightTool("held/wood_maul.glb"),
                _ => RightTool("held/camp_hatchet.glb"),
            },
            "crofter" or "gardener" => (h % 4UL) switch
            {
                0UL => RightTool("held/woodsman_billhook.glb"),
                1UL => RightTool("held/felling_axe.glb"),
                2UL => RightTool("held/trench_mattock.glb"),
                _ => RightTool("held/trench_spade.glb"),
            },
            "labourer" => (h % 6UL) switch
            {
                0UL => RightTool("held/miners_pickaxe.glb"),
                1UL => RightTool("held/geologists_rock_pick.glb"),
                2UL => RightTool("held/blacksmith_hammer.glb"),
                3UL => RightTool("held/iron_crowbar.glb"),
                4UL => RightTool("held/trench_mattock.glb"),
                _ => RightTool("held/trench_spade.glb"),
            },
            "dockhand" => (h % 9UL) switch
            {
                0UL => RightTool("held/naval_cutlass_1841.glb"),
                1UL => LeftUtility("held/bullseye_lantern.glb"),
                2UL => RightTool("held/sailors_dirk.glb"),
                3UL => RightTool("held/iron_crowbar.glb"),
                4UL => LeftUtility("held/brass_spyglass.glb"),
                5UL => RightTool("held/percussion_pistol.glb"),
                6UL => RightTool("held/brass_blunderbuss.glb"),
                7UL => LeftUtility("held/fishing_creel.glb"),
                _ => RightStaff("held/harbour_gaff.glb"),
            },
            "traveller" => (h % 29UL) switch
            {
                0UL => RightStaff("held/alpenstock.glb"),
                1UL => RightStaff("held/boar_spear.glb"),
                2UL => RightTool("held/cavalry_sabre_1840.glb"),
                3UL => LeftUtility("held/brass_spyglass.glb"),
                4UL => LeftUtility("held/pocket_compass.glb"),
                5UL => LeftUtility("held/brass_oil_flask.glb"),
                6UL => RightTool("held/flintlock_pistol.glb"),
                7UL => RightTool("held/percussion_rifle.glb"),
                8UL => RightTool("held/flintlock_musket.glb"),
                9UL => RightTool("held/double_barrel_fowler.glb"),
                10UL => RightTool("held/percussion_revolver.glb"),
                11UL => RightTool("held/rifled_musket.glb"),
                12UL => RightTool("held/military_rifle.glb"),
                13UL => RightTool("held/cavalry_carbine.glb"),
                14UL => RightTool("held/kentucky_rifle.glb"),
                15UL => RightTool("held/dragoon_revolver.glb"),
                16UL => RightTool("held/coach_gun.glb"),
                17UL => RightTool("held/breech_carbine.glb"),
                18UL => RightTool("held/revolving_rifle.glb"),
                19UL => LeftUtility("held/powder_horn.glb"),
                20UL => LeftUtility("held/powder_flask.glb"),
                21UL => LeftUtility("held/cap_pouch.glb"),
                22UL => LeftUtility("held/cartridge_box.glb"),
                23UL => LeftUtility("held/tin_canteen.glb"),
                24UL => LeftUtility("held/tinderbox.glb"),
                25UL => LeftUtility("held/map_case.glb"),
                26UL => LeftUtility("held/medical_roll.glb"),
                27UL => LeftUtility("held/ration_pack.glb"),
                _ => LeftUtility("held/tin_coffee_pot.glb"),
            },
            "butcher" => RightTool("held/bowie_knife.glb"),
            "keeper" or "reckoner" or "trader" or "provisioner" or "innkeeper" => (h % 16UL) switch
            {
                0UL => LeftUtility("held/bullseye_lantern.glb"),
                1UL => LeftUtility("held/pitch_torch.glb"),
                2UL => RightTool("held/officer_spadroon.glb"),
                3UL => LeftUtility("held/brass_spyglass.glb"),
                4UL => LeftUtility("held/pocket_compass.glb"),
                5UL => LeftUtility("held/brass_oil_flask.glb"),
                6UL => RightTool("held/pepperbox_revolver.glb"),
                7UL => RightTool("held/pocket_derringer.glb"),
                8UL => RightTool("held/dueling_pistol.glb"),
                9UL => LeftUtility("held/bullet_mold.glb"),
                10UL => LeftUtility("held/pocket_watch.glb"),
                11UL => LeftUtility("held/map_case.glb"),
                12UL => LeftUtility("held/apothecary_bottle.glb"),
                13UL => LeftUtility("held/tin_coffee_pot.glb"),
                14UL => LeftUtility("held/straight_razor.glb"),
                _ => null,
            },
            "townsfolk" or "tavern-hand" => (h % 8UL) switch
            {
                0UL => LeftUtility("held/bullseye_lantern.glb"),
                1UL => RightStaff("held/alpenstock.glb"),
                2UL => LeftUtility("held/fishing_creel.glb"),
                3UL => LeftUtility("held/tin_coffee_pot.glb"),
                4UL => LeftUtility("held/ration_pack.glb"),
                _ => null,
            },
            _ => null,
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

    private static PersonHeldPropBinding RightTool(string path) =>
        new(path, RightHandJoint, RightHandToolTransform);

    private static PersonHeldPropBinding RightStaff(string path) =>
        new(path, RightHandJoint, RightHandStaffTransform);

    private static PersonHeldPropBinding LeftUtility(string path) =>
        new(path, LeftHandJoint, LeftHandUtilityTransform);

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
