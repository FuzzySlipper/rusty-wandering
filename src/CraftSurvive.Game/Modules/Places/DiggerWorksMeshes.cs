using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Places;

/// <summary>
/// The diggers' water works above the excavations (#11398) as static meshes: each excavation's dam (its dressed blocks, its sluice
/// gate and the silted reservoir behind it) and its flume (the carved trough's spans on their trestles, from the dam to the rim
/// and down the canyon's wall) as one mesh, drawn out to <see cref="DrawMetres"/>, past the near ground, so the flume reads from
/// across the canyon; their blocks, silt and posts collide near the player. Built from the underground plan's laid-out
/// structures, never waiting on a city's plan.
/// </summary>
internal sealed class DiggerWorksMeshes : IDisposable
{
    /// <summary>A structure's works are drawn while its portal is this near (they reach up to about a kilometre behind it).</summary>
    internal const double DrawMetres = 1800;

    private const double GatherStepMetres = 64, CollisionMetres = 64, CollisionStepMetres = 16;
    private const float Roughness = 0.9f;

    /// <summary>The pieces, from the dungeon kit (#11397).</summary>
    private const string FlumeModel = "models/dungeon-kit/digger-flume.prop-mesh.json", GateModel = "models/dungeon-kit/digger-sluice-gate.prop-mesh.json";

    private const string MasonryTexture = "textures/construction/masonry.png", TimberTexture = "textures/construction/timber.png",
        SiltTexture = "textures/cave-materials/silt.png";

    /// <summary>Vertex colour of the boxes: white, no wind.</summary>
    private static readonly Color SolidVertex = new(1f, 1f, 1f, 0f);

    /// <summary>Static collision ids, disjoint from the crossings' (0x7000_0000) and the dungeon kit's (0x8000_0000).</summary>
    private const ulong CollisionAssetBase = 0x7800_0000UL, CollisionInstanceBase = 0x7800_0000UL;

    private readonly IEngineContext engine;
    private readonly WorldFrame frame;
    private readonly ProductContent content;
    private readonly Func<PlannedUnderground> underground;
    private readonly PropMaterials materials;
    private readonly Dictionary<string, MeshResourceCreateRequest> pieces = [];
    private readonly Dictionary<string, Built> cache = [];
    private readonly List<Built> standing = [];
    private readonly List<Built> retired = [];

    private (double X, double Z) gatheredAt = (double.NaN, double.NaN);

    /// <summary>Whether the last gathering met a city near the player still laying out its structures in the background.</summary>
    private bool gatherPending;
    private (double X, double Z) collidedAt = (double.NaN, double.NaN);
    private (long X, long Y, long Z) collidedOrigin;
    private ulong nextAssetId = CollisionAssetBase;
    private int layoutRevision, collidedRevision = -1;

    internal DiggerWorksMeshes(IEngineContext engine, WorldFrame frame, ProductContent content, Func<PlannedUnderground> underground)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.content = content ?? throw new ArgumentNullException(nameof(content));
        this.underground = underground ?? throw new ArgumentNullException(nameof(underground));
        materials = new PropMaterials(engine, _ => new PropMaterials.Finish(Roughness, 0f, 0f));
    }

    private sealed record Built(string Id, MeshResource Mesh, Appearance Appearance, Vector3 Anchor, Vector3 Min, Vector3 Max,
        Vector3[] CollisionPositions, Triangle[] CollisionTriangles, ulong AssetId);

    internal void Follow(Vector3 player)
    {
        // Gathered again on moving on, or while a city near was still laying out when last gathered: its works show as soon as
        // its plan is done, the player standing still or not (#11398 review).
        PlannedUnderground plan = underground();
        if (!double.IsNaN(gatheredAt.X) && Math.Max(Math.Abs(player.X - gatheredAt.X), Math.Abs(player.Z - gatheredAt.Z)) < GatherStepMetres
            && !(gatherPending && plan.StructuresLaidNear(gatheredAt.X, gatheredAt.Z, DrawMetres)))
        {
            return;
        }

        gatheredAt = (player.X, player.Z);
        List<PlannedUnderground.PlacedStructure> near = [];
        foreach (PlannedUnderground.PlacedStructure placed in plan.StructuresNearIfLaid(player.X, player.Z, DrawMetres))
        {
            CanyonStructure structure = placed.Structure;
            if (structure.Water is null) continue;
            double dx = structure.Site.OriginX - player.X, dz = structure.Site.OriginZ - player.Z;
            if ((dx * dx) + (dz * dz) <= DrawMetres * DrawMetres) near.Add(placed);
        }

        gatherPending = !plan.StructuresLaidNear(player.X, player.Z, DrawMetres);
        HashSet<string> keep = [.. near.Select(p => p.Structure.Id)];
        if (keep.SetEquals(standing.Select(b => b.Id))) return;
        standing.Clear();
        foreach (PlannedUnderground.PlacedStructure placed in near)
        {
            if (!cache.TryGetValue(placed.Structure.Id, out Built? built))
            {
                built = Build(placed.Structure.Id, placed.Structure.Water!);
                cache[placed.Structure.Id] = built;
            }

            standing.Add(built);
        }

        foreach (string key in cache.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            retired.Add(cache[key]);
            cache.Remove(key);
        }

        layoutRevision++;
    }

    internal IEnumerable<AppearanceFact> Facts => standing.Take((int)ProductIds.DiggerWorksLimit).Select((built, index) =>
        new AppearanceFact(ProductIds.DiggerWorksBase + (ulong)index, false, 0,
            new Transform(frame.ToLocal(built.Anchor.X, built.Anchor.Y, built.Anchor.Z), Quaternion.Identity, Vector3.One),
            built.Appearance, true, RenderLayer.Scene, ShadowCasting.Cast));

    internal bool CollisionStale(Vector3 player) =>
        collidedRevision != layoutRevision || collidedOrigin != frame.Origin || double.IsNaN(collidedAt.X)
        || Math.Max(Math.Abs(player.X - collidedAt.X), Math.Abs(player.Z - collidedAt.Z)) >= CollisionStepMetres;

    internal int AddCollision(Vector3 player, List<StaticMeshAsset> assets, List<Vector3> vertices, List<Triangle> triangles, List<StaticMeshInstance> instances)
    {
        collidedAt = (player.X, player.Z);
        collidedRevision = layoutRevision;
        collidedOrigin = frame.Origin;
        int added = 0;
        foreach (Built built in standing)
        {
            if (built.CollisionTriangles.Length == 0
                || player.X < built.Min.X - CollisionMetres || player.X > built.Max.X + CollisionMetres
                || player.Z < built.Min.Z - CollisionMetres || player.Z > built.Max.Z + CollisionMetres)
            {
                continue;
            }

            assets.Add(new StaticMeshAsset(built.AssetId, (uint)vertices.Count, (uint)built.CollisionPositions.Length,
                (uint)triangles.Count, (uint)built.CollisionTriangles.Length));
            vertices.AddRange(built.CollisionPositions);
            triangles.AddRange(built.CollisionTriangles);
            instances.Add(new StaticMeshInstance(CollisionInstanceBase + (ulong)added, built.AssetId,
                new Transform(frame.ToLocal(built.Anchor.X, built.Anchor.Y, built.Anchor.Z), Quaternion.Identity, Vector3.One)));
            added++;
        }

        return added;
    }

    internal void AfterAppearanceSnapshot()
    {
        foreach (Built built in retired)
        {
            built.Appearance.Dispose();
            built.Mesh.Dispose();
        }

        retired.Clear();
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture, $"diggerWorks={standing.Count}");

    public void Dispose()
    {
        standing.Clear();
        foreach (Built built in cache.Values.Concat(retired))
        {
            built.Appearance.Dispose();
            built.Mesh.Dispose();
        }

        cache.Clear();
        retired.Clear();
        materials.Dispose();
    }

    /// <summary>A piece's mesh as its prop mesh reads, its parts' materials the overworld's, read once.</summary>
    private MeshResourceCreateRequest Piece(string model)
    {
        if (!pieces.TryGetValue(model, out MeshResourceCreateRequest piece))
        {
            piece = PropMesh.Read(content, model, (role, texture) => materials.For(role, texture ?? TimberTexture));
            pieces[model] = piece;
        }

        return piece;
    }

    /// <summary>One excavation's works as one mesh about an anchor at its gate, and the collision of its blocks, silt and posts.</summary>
    private Built Build(string id, DiggerWaterWorks works)
    {
        Vector3 anchor = new(MathF.Floor(works.Gate.X), MathF.Floor(works.Gate.Y), MathF.Floor(works.Gate.Z));
        List<Vector3> positions = [], normals = [];
        List<Vector2> uvs = [];
        List<Color> colors = [];
        List<uint> indices = [];
        List<MeshGroup> groups = [];
        List<MeshMaterialBinding> bindings = [];

        void AddPiece(string model, Matrix4x4 transform)
        {
            MeshResourceCreateRequest piece = Piece(model);
            Matrix4x4 normalTransform = Matrix4x4.Invert(transform, out Matrix4x4 inverse) ? Matrix4x4.Transpose(inverse) : transform;
            uint first = (uint)positions.Count;
            ReadOnlySpan<Vector3> p = piece.Positions.Span, n = piece.Normals.Span;
            ReadOnlySpan<Vector2> uv = piece.Uvs.Span;
            ReadOnlySpan<Color> c = piece.Colors.Span;
            ReadOnlySpan<uint> ix = piece.Indices.Span;
            for (int i = 0; i < p.Length; i++)
            {
                positions.Add(Vector3.Transform(p[i], transform));
                normals.Add(Vector3.Normalize(Vector3.TransformNormal(n[i], normalTransform)));
                uvs.Add(uv.Length == 0 ? Vector2.Zero : uv[i]);
                colors.Add(c.Length == 0 ? SolidVertex : c[i]);
            }

            foreach (MeshGroup group in piece.Groups.Span)
            {
                (uint groupSlot, uint groupStart, uint groupCount) = group;
                uint start = (uint)indices.Count;
                for (uint k = 0; k < groupCount; k++) indices.Add(first + ix[(int)(groupStart + k)]);
                Material material = default!;
                foreach (MeshMaterialBinding binding in piece.Bindings.Span)
                {
                    (uint bindingSlot, Material bound) = binding;
                    if (bindingSlot == groupSlot) material = bound;
                }

                uint slot = (uint)groups.Count;
                groups.Add(new MeshGroup(slot, start, (uint)indices.Count - start));
                bindings.Add(new MeshMaterialBinding(slot, material));
            }
        }

        // The gate over the stream, its front downstream, sized to the crest.
        AddPiece(GateModel, Matrix4x4.CreateScale(works.GateScale) * Matrix4x4.CreateRotationY(works.GateYaw) * Matrix4x4.CreateTranslation(works.Gate - anchor));
        foreach (FlumeSpan span in works.Flume)
        {
            AddPiece(FlumeModel, SpanTransform(span, anchor));
        }

        List<Vector3> collisionPositions = [];
        List<Triangle> collisionTriangles = [];
        foreach (WorksMaterial kind in (ReadOnlySpan<WorksMaterial>)[WorksMaterial.Masonry, WorksMaterial.Timber, WorksMaterial.Silt])
        {
            uint start = (uint)indices.Count;
            foreach (WorksBox box in works.Boxes)
            {
                if (box.Material != kind) continue;
                List<Vector3> p = [], n = [];
                List<Vector2> uv = [];
                List<uint> ix = [];
                BoxMesh.Add(new PieceBox(Vector3.Zero, box.Half), p, n, uv, ix);
                Matrix4x4 turn = Matrix4x4.CreateRotationY(box.Yaw);
                uint first = (uint)positions.Count;
                uint collisionFirst = (uint)collisionPositions.Count;
                foreach (Vector3 corner in p)
                {
                    Vector3 at = Vector3.Transform(corner, turn) + box.Centre - anchor;
                    positions.Add(at);
                    if (box.Collides) collisionPositions.Add(at);
                }

                foreach (Vector3 normal in n) normals.Add(Vector3.TransformNormal(normal, turn));
                uvs.AddRange(uv);
                for (int c = 0; c < p.Count; c++) colors.Add(SolidVertex);
                foreach (uint i in ix) indices.Add(first + i);
                if (box.Collides)
                {
                    for (int t = 0; t + 2 < ix.Count; t += 3)
                    {
                        collisionTriangles.Add(new Triangle(collisionFirst + ix[t], collisionFirst + ix[t + 1], collisionFirst + ix[t + 2]));
                    }
                }
            }

            uint count = (uint)indices.Count - start;
            if (count == 0) continue;
            uint slot = (uint)groups.Count;
            groups.Add(new MeshGroup(slot, start, count));
            bindings.Add(new MeshMaterialBinding(slot, materials.For("solid", TextureFor(kind))));
        }

        MeshResourceCreateRequest request = new(positions.ToArray(), normals.ToArray(), uvs.ToArray(), colors.ToArray(), indices.ToArray(),
            groups.ToArray(), bindings.ToArray());
        MeshResource mesh = EngineClock.Time(() => engine.Graphics.CreateMeshResource(request));
        Appearance appearance = EngineClock.Time(() => engine.Graphics.CreateMeshAppearance(mesh));
        (Vector3 min, Vector3 max) = works.Bounds;
        return new Built(id, mesh, appearance, anchor, min, max, [.. collisionPositions], [.. collisionTriangles], nextAssetId++);
    }

    /// <summary>
    /// A span's piece from its trough's floor line: the piece's trough floor (3 m up its trestles) laid along the line, stretched to
    /// the span's length, its trestles upright (it turns about its own length only when it has fallen on its side).
    /// </summary>
    internal static Matrix4x4 SpanTransform(FlumeSpan span, Vector3 anchor)
    {
        Vector3 along = span.To - span.From;
        float length = along.Length();
        Vector3 x = along / length;
        Vector3 y = Vector3.Normalize(Vector3.UnitY - (x * x.Y));
        Vector3 z = Vector3.Cross(x, y);
        Vector3 middle = ((span.From + span.To) / 2) - anchor;
        Matrix4x4 basis = new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, middle.X, middle.Y, middle.Z, 1);
        return Matrix4x4.CreateTranslation(0, -DiggerWaterWorksPlanner.TroughOverFoot, 0)
            * Matrix4x4.CreateScale(length / DiggerWaterWorksPlanner.SpanMetres, 1, 1)
            * Matrix4x4.CreateRotationX(span.Roll)
            * basis;
    }

    private static string TextureFor(WorksMaterial material) => material switch
    {
        WorksMaterial.Masonry => MasonryTexture,
        WorksMaterial.Silt => SiltTexture,
        _ => TimberTexture,
    };
}
