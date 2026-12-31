using System.Numerics;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Things;

/// <summary>Visual descriptor of a world thing drawn by <see cref="WorldThingsPresenter"/> (#13108).</summary>
internal readonly record struct DrawnWorldThing(
    DrawnWorldThingKind Kind,
    Vector3 LocalPosition,
    Quaternion Rotation,
    Vector3 Scale)
{
    internal DrawnWorldThing(DrawnWorldThingKind kind, Vector3 localPosition, Quaternion rotation)
        : this(kind, localPosition, rotation, Vector3.One) { }
}

/// <summary>Distinct mesh silhouettes for interactive world things.</summary>
internal enum DrawnWorldThingKind : byte
{
    PieceDoorLeaf = 0,
    BlockDoorLeaf = 1,
    TowerGateLeaf = 2,
    CacheStocked = 3,
    CacheEmpty = 4,
    GroundBag = 5,
    SupplyCrate = 6,
    CampSupplies = 7,
    Keg = 8,
    HeavyCrate = 9,
    SmallParcel = 10,
    MarketStall = 11,
    LooseGoods = 12,
}

/// <summary>
/// Renders real 3D meshes for swinging door leaves, supply caches/chests, and ground drop bags (#13108)
/// in disjoint appearance IDs (<see cref="ProductIds.WorldThingsAppearanceBase"/>).
/// </summary>
internal sealed class WorldThingsPresenter : IDisposable
{
    private const float Roughness = 0.88f;

    // Frontier palette aligned with wiki/wandering-years/towns-and-explorers.md (Spanish brown timber,
    // weathered crate wood, canvas pack bundle).
    private static readonly Color DoorLeafColor = new(0.36f, 0.23f, 0.16f, 1f);
    private static readonly Color TowerGateLeafColor = new(0.30f, 0.29f, 0.27f, 1f);
    private static readonly Color CacheStockedColor = new(0.46f, 0.34f, 0.20f, 1f);
    private static readonly Color CacheEmptyColor = new(0.28f, 0.24f, 0.20f, 1f);
    private static readonly Color GroundBagColor = new(0.58f, 0.49f, 0.36f, 1f);
    private static readonly Color SupplyCrateColor = new(0.54f, 0.39f, 0.24f, 1f);
    private static readonly Color CampSuppliesColor = new(0.44f, 0.46f, 0.32f, 1f);
    private static readonly Color KegColor = new(0.39f, 0.25f, 0.16f, 1f);
    private static readonly Color HeavyCrateColor = new(0.26f, 0.27f, 0.30f, 1f);
    private static readonly Color SmallParcelColor = new(0.62f, 0.54f, 0.40f, 1f);
    private static readonly Color MarketStallColor = new(0.50f, 0.36f, 0.22f, 1f);
    private static readonly Color LooseGoodsColor = new(0.72f, 0.58f, 0.36f, 1f);
    private static readonly Color WhiteVertex = new(1f, 1f, 1f, 0f);

    /// <summary>Door leaf dimensions for a built <see cref="PieceKind.Doorway"/> opening (1.7 m × 2.5 m).</summary>
    internal const float PieceDoorWidth = PieceCatalog.DoorWidth - 0.04f;
    internal const float PieceDoorHeight = PieceCatalog.DoorHeight - 0.04f;
    internal const float DoorLeafThickness = 0.12f;

    /// <summary>Door leaf dimensions for a voxel <c>BlockEntityKind.Door</c> cell (1.0 m × 2.0 m).</summary>
    internal const float BlockDoorWidth = 0.96f;
    internal const float BlockDoorHeight = 1.96f;

    /// <summary>Ancient tower gate leaf thickness (unit width × unit height mesh scaled to each tower's shell, R13108-7).</summary>
    internal const float TowerGateLeafThickness = 0.22f;

    /// <summary>Supply cache / placed chest box size.</summary>
    internal static readonly Vector3 CacheSize = new(0.84f, 0.54f, 0.56f);

    /// <summary>Ground drop bag bundle size.</summary>
    internal static readonly Vector3 BagSize = new(0.48f, 0.32f, 0.42f);

    /// <summary>Town market stall counter display box size (#13273).</summary>
    internal static readonly Vector3 MarketStallSize = new(0.96f, 0.85f, 0.64f);

    /// <summary>Unattended loose town goods parcel/basket size (#13273).</summary>
    internal static readonly Vector3 LooseGoodsSize = new(0.32f, 0.22f, 0.32f);

    private readonly Dictionary<DrawnWorldThingKind, (Material Mat, MeshResource Mesh, Appearance Look)> visuals = [];
    private bool disposed;

    internal WorldThingsPresenter(IEngineContext engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        // Door leaves are pivoted at their left hinge x = 0 so Quaternion yaw rotates smoothly 0 -> 90 deg.
        visuals[DrawnWorldThingKind.PieceDoorLeaf] = BuildBox(
            engine,
            new PieceBox(new Vector3(PieceDoorWidth * 0.5f, PieceDoorHeight * 0.5f, 0f), new Vector3(PieceDoorWidth * 0.5f, PieceDoorHeight * 0.5f, DoorLeafThickness * 0.5f)),
            DoorLeafColor);
        visuals[DrawnWorldThingKind.BlockDoorLeaf] = BuildBox(
            engine,
            new PieceBox(new Vector3(BlockDoorWidth * 0.5f, BlockDoorHeight * 0.5f, 0f), new Vector3(BlockDoorWidth * 0.5f, BlockDoorHeight * 0.5f, DoorLeafThickness * 0.5f)),
            DoorLeafColor);
        visuals[DrawnWorldThingKind.TowerGateLeaf] = BuildBox(
            engine,
            new PieceBox(new Vector3(0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, TowerGateLeafThickness * 0.5f)),
            TowerGateLeafColor);
        visuals[DrawnWorldThingKind.CacheStocked] = BuildBox(
            engine,
            new PieceBox(new Vector3(0f, CacheSize.Y * 0.5f, 0f), CacheSize * 0.5f),
            CacheStockedColor);
        visuals[DrawnWorldThingKind.CacheEmpty] = BuildBox(
            engine,
            new PieceBox(new Vector3(0f, CacheSize.Y * 0.5f, 0f), CacheSize * 0.5f),
            CacheEmptyColor);
        visuals[DrawnWorldThingKind.GroundBag] = BuildBox(
            engine,
            new PieceBox(new Vector3(0f, BagSize.Y * 0.5f, 0f), BagSize * 0.5f),
            GroundBagColor);
        visuals[DrawnWorldThingKind.SupplyCrate] = BuildBox(
            engine,
            new PieceBox(Vector3.Zero, CarryableCatalog.ProfileOf(WorldContainerKind.SupplyCrate).HalfExtents),
            SupplyCrateColor);
        visuals[DrawnWorldThingKind.CampSupplies] = BuildBox(
            engine,
            new PieceBox(Vector3.Zero, CarryableCatalog.ProfileOf(WorldContainerKind.CampSupplies).HalfExtents),
            CampSuppliesColor);
        visuals[DrawnWorldThingKind.Keg] = BuildBox(
            engine,
            new PieceBox(Vector3.Zero, CarryableCatalog.ProfileOf(WorldContainerKind.Keg).HalfExtents),
            KegColor);
        visuals[DrawnWorldThingKind.HeavyCrate] = BuildBox(
            engine,
            new PieceBox(Vector3.Zero, CarryableCatalog.ProfileOf(WorldContainerKind.HeavyCrate).HalfExtents),
            HeavyCrateColor);
        visuals[DrawnWorldThingKind.SmallParcel] = BuildBox(
            engine,
            new PieceBox(Vector3.Zero, CarryableCatalog.ProfileOf(WorldContainerKind.SmallParcel).HalfExtents),
            SmallParcelColor);
        visuals[DrawnWorldThingKind.MarketStall] = BuildBox(
            engine,
            new PieceBox(new Vector3(0f, MarketStallSize.Y * 0.5f, 0f), MarketStallSize * 0.5f),
            MarketStallColor);
        visuals[DrawnWorldThingKind.LooseGoods] = BuildBox(
            engine,
            new PieceBox(new Vector3(0f, LooseGoodsSize.Y * 0.5f, 0f), LooseGoodsSize * 0.5f),
            LooseGoodsColor);
    }

    internal AppearanceFact[] BuildFacts(IReadOnlyList<DrawnWorldThing> drawn)
    {
        if (disposed || drawn.Count == 0) return [];
        int count = Math.Min(drawn.Count, ProductIds.WorldThingsAppearanceLimit);
        AppearanceFact[] facts = new AppearanceFact[count];
        for (int i = 0; i < count; i++)
        {
            DrawnWorldThing item = drawn[i];
            Appearance look = visuals[item.Kind].Look;
            facts[i] = new AppearanceFact(
                ProductIds.WorldThingsAppearanceBase + (ulong)i,
                false,
                0,
                new Transform(item.LocalPosition, item.Rotation, item.Scale),
                look,
                Visible: true,
                RenderLayer.Scene);
        }

        return facts;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach ((Material mat, MeshResource mesh, Appearance look) in visuals.Values)
        {
            look.Dispose();
            mesh.Dispose();
            mat.Dispose();
        }
        visuals.Clear();
    }

    private static (Material, MeshResource, Appearance) BuildBox(IEngineContext engine, PieceBox box, Color srgb)
    {
        List<Vector3> positions = [];
        List<Vector3> normals = [];
        List<Vector2> uvs = [];
        List<uint> indices = [];
        BoxMesh.Add(box, positions, normals, uvs, indices);
        Color[] colors = new Color[positions.Count];
        Array.Fill(colors, WhiteVertex);
        Material mat = engine.Graphics.CreateMaterial(new MaterialRequest(
            srgb.Linear(),
            default(RenderResourceReference),
            Roughness,
            ColourSpace.White,
            Vector3.Zero,
            0f,
            true));
        MeshResource mesh = engine.Graphics.CreateMeshResource(new MeshResourceCreateRequest(
            positions.ToArray(),
            normals.ToArray(),
            uvs.ToArray(),
            colors,
            indices.ToArray(),
            new MeshGroup[] { new(0, 0, (uint)indices.Count) },
            new MeshMaterialBinding[] { new(0, mat) }));
        Appearance look = engine.Graphics.CreateMeshAppearance(mesh);
        return (mat, mesh, look);
    }
}
