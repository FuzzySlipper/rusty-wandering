using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// A kit piece standing in a town, as walking collision: its mesh, and where and how it stands in world metres; or, with a
/// size, a box of that size (<see cref="TownCollision.Box"/>) centred at its origin.
/// </summary>
/// <param name="Keeper">The service whose keeper this is, if it is one.</param>
internal readonly record struct TownSolid(string Mesh, (double X, double Y, double Z) Origin, Quaternion Turn, Vector3? Size = null, string? Keeper = null);

/// <summary>
/// A walked town's kit pieces as the walking session's static collision (#11405): each kit mesh collides as its own drawn
/// triangles, read once from its GLB (one node, no node transform, indexed triangles, as authoring/tools/towns/export_kit.py
/// writes them), one asset per mesh and an instance per standing piece. A porch, a canopy's posts and a pier's deck are walked
/// as they are drawn, so the keepers' spots and the doors stay open; the swinging signs and the keepers' figures do not collide.
/// </summary>
internal sealed class TownCollision(ProductContent content)
{
    private const ulong AssetBase = 0x6800_0000UL, InstanceBase = 0x6800_0000UL;
    internal const ulong KeeperInstanceBase = 0x6880_0000UL, KeeperInstanceEnd = 0x6900_0000UL;

    /// <summary>True when a static-mesh hit instance belongs to a town keeper's solid body proxy rather than a wall or building (#13273).</summary>
    internal static bool IsKeeperSolidInstance(ulong instanceId) =>
        instanceId >= KeeperInstanceBase && instanceId < KeeperInstanceEnd;
    private const int GlbHeaderBytes = 12, ChunkHeaderBytes = 8, TrianglesMode = 4;
    private const int UnsignedByte = 5121, UnsignedShort = 5123, UnsignedInt = 5125, Float = 5126;

    /// <summary>The mesh name of a box solid: a unit cube about its origin, scaled to the solid's size.</summary>
    internal const string Box = "box";

    private static readonly Vector3[] CubeVertices = [.. Enumerable.Range(0, 8).Select(corner =>
        new Vector3((corner & 1) == 0 ? -.5f : .5f, (corner & 2) == 0 ? -.5f : .5f, (corner & 4) == 0 ? -.5f : .5f))];
    // Corner bits: 1 = +X, 2 = +Y, 4 = +Z; each face wound anticlockwise seen from outside.
    private static readonly Triangle[] CubeTriangles =
    [
        new(0, 2, 3), new(0, 3, 1), new(4, 5, 7), new(4, 7, 6), new(0, 4, 6), new(0, 6, 2),
        new(1, 3, 7), new(1, 7, 5), new(0, 1, 5), new(0, 5, 4), new(2, 6, 7), new(2, 7, 3),
    ];

    private readonly Dictionary<string, (Vector3[] Vertices, Triangle[] Triangles)> shapes = new() { [Box] = (CubeVertices, CubeTriangles) };

    /// <summary>
    /// The standing pieces added to a composition another owner hands to the Engine: their assets after the ones already there,
    /// each instance's transform in world metres (the walking world moves it to its session's frame).
    /// </summary>
    internal void Add(IReadOnlyList<TownSolid> solids, List<StaticMeshAsset> assets, List<Vector3> vertices, List<Triangle> triangles,
        List<StaticMeshInstance> instances)
    {
        Dictionary<string, ulong> added = [];
        ulong instance = InstanceBase + (ulong)instances.Count;
        ulong keeperInstance = KeeperInstanceBase;
        foreach (TownSolid solid in solids)
        {
            if (!added.TryGetValue(solid.Mesh, out ulong asset))
            {
                (Vector3[] shapeVertices, Triangle[] shapeTriangles) = Shape(solid.Mesh);
                asset = AssetBase + (ulong)assets.Count;
                assets.Add(new StaticMeshAsset(asset, (uint)vertices.Count, (uint)shapeVertices.Length, (uint)triangles.Count, (uint)shapeTriangles.Length));
                vertices.AddRange(shapeVertices);
                triangles.AddRange(shapeTriangles);
                added[solid.Mesh] = asset;
            }

            Vector3 at = new((float)solid.Origin.X, (float)solid.Origin.Y, (float)solid.Origin.Z);
            ulong solidId = solid.Keeper is not null ? keeperInstance++ : instance++;
            instances.Add(new StaticMeshInstance(solidId, asset, new Transform(at, solid.Turn, solid.Size ?? Vector3.One)));
        }
    }

    /// <summary>A kit mesh's triangles, read once.</summary>
    internal (Vector3[] Vertices, Triangle[] Triangles) Shape(string mesh)
    {
        if (!shapes.TryGetValue(mesh, out (Vector3[] Vertices, Triangle[] Triangles) shape))
        {
            shape = Read(content.ReadFile(mesh).Bytes.Span, mesh);
            shapes[mesh] = shape;
        }

        return shape;
    }

    /// <summary>A GLB's triangles: every triangle primitive of every mesh, its positions in the mesh's own metres.</summary>
    internal static (Vector3[] Vertices, Triangle[] Triangles) Read(ReadOnlySpan<byte> glb, string name)
    {
        int jsonLength = BinaryPrimitives.ReadInt32LittleEndian(glb[GlbHeaderBytes..]);
        int binAt = GlbHeaderBytes + ChunkHeaderBytes + jsonLength;
        int binLength = BinaryPrimitives.ReadInt32LittleEndian(glb[binAt..]);
        ReadOnlySpan<byte> bin = glb.Slice(binAt + ChunkHeaderBytes, binLength);
        using JsonDocument document = JsonDocument.Parse(glb.Slice(GlbHeaderBytes + ChunkHeaderBytes, jsonLength).ToArray());
        JsonElement root = document.RootElement;
        foreach (JsonElement node in root.GetProperty("nodes").EnumerateArray())
        {
            if (node.TryGetProperty("matrix", out _) || node.TryGetProperty("translation", out _) || node.TryGetProperty("rotation", out _)
                || node.TryGetProperty("scale", out _) || node.TryGetProperty("children", out _))
                throw new InvalidDataException($"Town kit mesh '{name}' must be exported without node transforms.");
        }

        JsonElement accessors = root.GetProperty("accessors"), views = root.GetProperty("bufferViews");
        List<Vector3> vertices = [];
        List<Triangle> triangles = [];
        foreach (JsonElement mesh in root.GetProperty("meshes").EnumerateArray())
        {
            foreach (JsonElement primitive in mesh.GetProperty("primitives").EnumerateArray())
            {
                if (primitive.TryGetProperty("mode", out JsonElement mode) && mode.GetInt32() != TrianglesMode) continue;
                uint first = (uint)vertices.Count;
                JsonElement positions = accessors[primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32()];
                if (positions.GetProperty("componentType").GetInt32() != Float || positions.GetProperty("type").GetString() != "VEC3")
                    throw new InvalidDataException($"Town kit mesh '{name}' has positions that are not float triples.");
                (int dataAt, int stride) = View(views, positions, 12);
                ReadOnlySpan<byte> data = bin[dataAt..];
                int count = positions.GetProperty("count").GetInt32();
                for (int i = 0; i < count; i++)
                {
                    ReadOnlySpan<byte> at = data[(i * stride)..];
                    vertices.Add(new(BinaryPrimitives.ReadSingleLittleEndian(at), BinaryPrimitives.ReadSingleLittleEndian(at[4..]),
                        BinaryPrimitives.ReadSingleLittleEndian(at[8..])));
                }

                if (!primitive.TryGetProperty("indices", out JsonElement indexed))
                {
                    for (uint i = 0; i + 2 < (uint)count; i += 3) triangles.Add(new Triangle(first + i, first + i + 1, first + i + 2));
                    continue;
                }

                JsonElement indices = accessors[indexed.GetInt32()];
                int type = indices.GetProperty("componentType").GetInt32();
                int size = type switch { UnsignedByte => 1, UnsignedShort => 2, UnsignedInt => 4, _ => throw new InvalidDataException($"Town kit mesh '{name}' has indices of type {type}.") };
                (int indexAt, int step) = View(views, indices, size);
                ReadOnlySpan<byte> index = bin[indexAt..];
                int indexCount = indices.GetProperty("count").GetInt32();
                for (int i = 0; i + 2 < indexCount; i += 3)
                    triangles.Add(new Triangle(first + Index(index, i, step, size), first + Index(index, i + 1, step, size), first + Index(index, i + 2, step, size)));
            }
        }

        return ([.. vertices], [.. triangles]);

        static (int Offset, int Stride) View(JsonElement views, JsonElement accessor, int size)
        {
            JsonElement view = views[accessor.GetProperty("bufferView").GetInt32()];
            int offset = (view.TryGetProperty("byteOffset", out JsonElement viewOffset) ? viewOffset.GetInt32() : 0)
                + (accessor.TryGetProperty("byteOffset", out JsonElement accessorOffset) ? accessorOffset.GetInt32() : 0);
            int stride = view.TryGetProperty("byteStride", out JsonElement byteStride) ? byteStride.GetInt32() : size;
            return (offset, stride);
        }

        static uint Index(ReadOnlySpan<byte> data, int i, int stride, int size) => size switch
        {
            1 => data[i * stride],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(data[(i * stride)..]),
            _ => BinaryPrimitives.ReadUInt32LittleEndian(data[(i * stride)..]),
        };
    }
}
