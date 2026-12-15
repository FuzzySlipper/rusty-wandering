using System.Numerics;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// Dynamic 3D presentation of the mist-sump guideline (#10173): a 6-sided tubular rope mesh
/// following the Verlet nodes (narrowing and shifting to warning amber-red where frayed, pulsing
/// bright along travelling tug waves, glowing calm teal-gold when secured, and splitting cleanly
/// into two drooping broken tails when severed), plus iron-and-brass piton stakes at each anchor.
/// Uses deferred resource retirement in <see cref="AfterAppearanceSnapshot"/> so replaced meshes
/// are never disposed while the renderer holds a reference.
/// </summary>
internal sealed class GuidelineLook : IDisposable
{
    private const int TubeSides = 6;
    private const float RopeRadiusMetres = 0.038f;
    private const float PitonRadiusMetres = 0.055f;
    private const float PitonCapExtraHeight = 0.14f;
    private const float RopeRoughness = 0.82f;
    private const float PitonRoughness = 0.45f;

    private static readonly Color White = new(1f, 1f, 1f, 1f);
    private static readonly Color HempColor = new(0.92f, 0.80f, 0.54f, 1f);
    private static readonly Color SecuredColor = new(0.62f, 0.94f, 0.78f, 1f);
    private static readonly Color FrayColor = new(1.00f, 0.30f, 0.14f, 1f);
    private static readonly Color TugPulseColor = new(1.00f, 0.96f, 0.72f, 1f);
    private static readonly Color SeveredColor = new(0.65f, 0.50f, 0.42f, 1f);
    private static readonly Color PitonShaftColor = new(0.32f, 0.34f, 0.38f, 1f);
    private static readonly Color PitonCapColor = new(0.98f, 0.82f, 0.42f, 1f);
    private static readonly Color PitonSecuredCapColor = new(0.55f, 0.98f, 0.78f, 1f);

    private readonly IEngineContext engine;
    private readonly List<(MeshResource Mesh, Appearance Look)> retired = [];
    private Material? ropeMaterial;
    private Material? pitonMaterial;
    private MeshResource? activeMesh;
    private Appearance? activeAppearance;
    private bool disposed;

    internal GuidelineLook(IEngineContext engine)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    internal IEnumerable<AppearanceFact> Facts
    {
        get
        {
            if (activeAppearance is Appearance look)
            {
                yield return new AppearanceFact(
                    ProductIds.GuidelineAppearanceBase,
                    false,
                    0UL,
                    new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One),
                    look,
                    true,
                    RenderLayer.Scene);
            }
        }
    }

    /// <summary>Rebuilds the 3D rope and piton mesh from the current simulation state in local frame coordinates.</summary>
    internal void Refresh(GuidelineSimulation sim, Func<Vector3, Vector3> toLocal)
    {
        if (disposed) return;

        RetireActive();
        if (sim.Status == GuidelineStatus.Inactive || sim.Nodes.Count < 2)
            return;

        EnsureMaterials();

        List<Vector3> positions = [];
        List<Vector3> normals = [];
        List<Vector2> uvs = [];
        List<Color> colors = [];
        List<uint> ropeIndices = [];
        List<uint> pitonIndices = [];

        IReadOnlyList<GuidelineNode> nodes = sim.Nodes;
        Vector3[] localPos = new Vector3[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
            localPos[i] = toLocal(nodes[i].Position);

        // Build intact strand(s); when severed, split cleanly into [0..severSplitIndex] and [severSplitIndex+1..end].
        if (sim.Status == GuidelineStatus.Severed && sim.SeverSplitIndex >= 0 && sim.SeverSplitIndex < nodes.Count - 1)
        {
            AppendStrand(nodes, localPos, 0, sim.SeverSplitIndex, sim.Status, positions, normals, uvs, colors, ropeIndices);
            AppendStrand(nodes, localPos, sim.SeverSplitIndex + 1, nodes.Count - 1, sim.Status, positions, normals, uvs, colors, ropeIndices);
        }
        else
        {
            AppendStrand(nodes, localPos, 0, nodes.Count - 1, sim.Status, positions, normals, uvs, colors, ropeIndices);
        }

        // Add iron piton stakes with bright glowing cap rings at every pinned piton node.
        Color capColor = sim.Status == GuidelineStatus.Secured ? PitonSecuredCapColor : PitonCapColor;
        for (int i = 0; i < nodes.Count; i++)
        {
            if (!nodes[i].IsPiton) continue;
            Vector3 top = localPos[i];
            Vector3 floor = toLocal(new Vector3(nodes[i].Position.X, nodes[i].FloorY, nodes[i].Position.Z));
            AppendPiton(floor, top, capColor, positions, normals, uvs, colors, pitonIndices);
        }

        // If actively under attack, add a visible pulsing fray-knot cluster at the bite site.
        if (sim.UnderAttack && sim.LastGnawNodeIndex >= 0 && sim.LastGnawNodeIndex < localPos.Length)
        {
            Vector3 bitePos = localPos[sim.LastGnawNodeIndex];
            AppendFrayBurstKnot(bitePos, sim.ActiveWaveStrength, positions, normals, uvs, colors, ropeIndices);
        }

        if (ropeIndices.Count == 0 && pitonIndices.Count == 0)
            return;

        List<uint> allIndices = new(ropeIndices.Count + pitonIndices.Count);
        List<MeshGroup> groups = [];
        List<MeshMaterialBinding> bindings = [];

        if (ropeIndices.Count > 0)
        {
            uint start = (uint)allIndices.Count;
            allIndices.AddRange(ropeIndices);
            groups.Add(new MeshGroup(0, start, (uint)ropeIndices.Count));
            bindings.Add(new MeshMaterialBinding(0, ropeMaterial!));
        }

        if (pitonIndices.Count > 0)
        {
            uint start = (uint)allIndices.Count;
            allIndices.AddRange(pitonIndices);
            uint groupIdx = (uint)groups.Count;
            groups.Add(new MeshGroup(groupIdx, start, (uint)pitonIndices.Count));
            bindings.Add(new MeshMaterialBinding(groupIdx, pitonMaterial!));
        }

        MeshResource mesh = engine.Graphics.CreateMeshResource(new MeshResourceCreateRequest(
            positions.ToArray(),
            normals.ToArray(),
            uvs.ToArray(),
            colors.ToArray(),
            allIndices.ToArray(),
            groups.ToArray(),
            bindings.ToArray()));
        activeMesh = mesh;
        activeAppearance = engine.Graphics.CreateMeshAppearance(mesh);
    }

    internal void Clear() => RetireActive();

    internal void AfterAppearanceSnapshot()
    {
        if (retired.Count == 0) return;
        for (int i = 0; i < retired.Count; i++)
        {
            retired[i].Look.Dispose();
            retired[i].Mesh.Dispose();
        }
        retired.Clear();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        RetireActive();
        AfterAppearanceSnapshot();
        ropeMaterial?.Dispose();
        pitonMaterial?.Dispose();
        ropeMaterial = null;
        pitonMaterial = null;
    }

    private void RetireActive()
    {
        if (activeMesh is MeshResource mesh && activeAppearance is Appearance look)
        {
            retired.Add((mesh, look));
            activeMesh = null;
            activeAppearance = null;
        }
    }

    private void EnsureMaterials()
    {
        // Subtle unlit-friendly self-illumination via Unlit=true so the rope stays readable inside
        // volumetric mist without needing a separate light source along every metre of line.
        ropeMaterial ??= engine.Graphics.CreateMaterial(
            new MaterialRequest(White, default, RopeRoughness, White, new Vector3(0.18f, 0.14f, 0.08f), 0f, false) with { Unlit = true });
        pitonMaterial ??= engine.Graphics.CreateMaterial(
            new MaterialRequest(White, default, PitonRoughness, White, new Vector3(0.08f, 0.07f, 0.05f), 0f, false) with { Unlit = true });
    }

    private static void AppendStrand(
        IReadOnlyList<GuidelineNode> nodes,
        Vector3[] localPos,
        int first,
        int last,
        GuidelineStatus status,
        List<Vector3> positions,
        List<Vector3> normals,
        List<Vector2> uvs,
        List<Color> colors,
        List<uint> indices)
    {
        if (last - first < 1) return;

        int ringCount = (last - first) + 1;
        uint baseVertex = (uint)positions.Count;
        float arcLength = 0f;

        for (int r = 0; r < ringCount; r++)
        {
            int idx = first + r;
            Vector3 p = localPos[idx];
            if (r > 0)
                arcLength += Vector3.Distance(localPos[idx - 1], p);

            Vector3 tangent;
            if (r == 0) tangent = localPos[idx + 1] - p;
            else if (r == ringCount - 1) tangent = p - localPos[idx - 1];
            else tangent = localPos[idx + 1] - localPos[idx - 1];
            tangent = tangent.LengthSquared() > 1e-6f ? Vector3.Normalize(tangent) : Vector3.UnitZ;

            Vector3 up = MathF.Abs(Vector3.Dot(tangent, Vector3.UnitY)) > 0.95f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 right = Vector3.Normalize(Vector3.Cross(up, tangent));
            Vector3 binormal = Vector3.Cross(tangent, right);

            GuidelineNode node = nodes[idx];
            // Frayed sections visibly thin and jag slightly; tug waves swell slightly as the pulse passes.
            float radius = RopeRadiusMetres * (1f - (node.Fray * 0.42f) + (node.TugWave * 0.35f));
            Color ringColor = NodeColor(node, status);

            for (int s = 0; s < TubeSides; s++)
            {
                float angle = (2f * MathF.PI * s) / TubeSides;
                float jag = node.Fray > 0.1f && (s % 2 == 0) ? 1f + (node.Fray * 0.55f) : 1f;
                Vector3 dir = (right * MathF.Cos(angle)) + (binormal * MathF.Sin(angle));
                positions.Add(p + (dir * (radius * jag)));
                normals.Add(dir);
                uvs.Add(new Vector2((float)s / TubeSides, arcLength));
                colors.Add(ringColor);
            }
        }

        for (int r = 0; r < ringCount - 1; r++)
        {
            uint rowA = baseVertex + (uint)(r * TubeSides);
            uint rowB = baseVertex + (uint)((r + 1) * TubeSides);
            for (int s = 0; s < TubeSides; s++)
            {
                uint sNext = (uint)((s + 1) % TubeSides);
                uint a0 = rowA + (uint)s;
                uint a1 = rowA + sNext;
                uint b0 = rowB + (uint)s;
                uint b1 = rowB + sNext;
                indices.Add(a0); indices.Add(b0); indices.Add(b1);
                indices.Add(a0); indices.Add(b1); indices.Add(a1);
            }
        }
    }

    private static void AppendPiton(
        Vector3 floor,
        Vector3 ropeTop,
        Color capColor,
        List<Vector3> positions,
        List<Vector3> normals,
        List<Vector2> uvs,
        List<Color> colors,
        List<uint> indices)
    {
        Vector3 capTop = ropeTop + (Vector3.UnitY * PitonCapExtraHeight);
        AppendCylinder(floor, ropeTop, PitonRadiusMetres, PitonShaftColor, positions, normals, uvs, colors, indices);
        AppendCylinder(ropeTop, capTop, PitonRadiusMetres * 1.35f, capColor, positions, normals, uvs, colors, indices);
    }

    private static void AppendFrayBurstKnot(
        Vector3 centre,
        float pulse,
        List<Vector3> positions,
        List<Vector3> normals,
        List<Vector2> uvs,
        List<Color> colors,
        List<uint> indices)
    {
        float r = 0.14f + (pulse * 0.08f);
        Color glow = LerpColor(FrayColor, TugPulseColor, pulse * 0.6f);
        AppendCylinder(centre - new Vector3(0f, r, 0f), centre + new Vector3(0f, r, 0f), r * 0.85f, glow, positions, normals, uvs, colors, indices);
    }

    private static void AppendCylinder(
        Vector3 bottom,
        Vector3 top,
        float radius,
        Color color,
        List<Vector3> positions,
        List<Vector3> normals,
        List<Vector2> uvs,
        List<Color> colors,
        List<uint> indices)
    {
        uint baseVertex = (uint)positions.Count;
        for (int ring = 0; ring < 2; ring++)
        {
            Vector3 c = ring == 0 ? bottom : top;
            for (int s = 0; s < TubeSides; s++)
            {
                float angle = (2f * MathF.PI * s) / TubeSides;
                Vector3 dir = new(MathF.Cos(angle), 0f, MathF.Sin(angle));
                positions.Add(c + (dir * radius));
                normals.Add(dir);
                uvs.Add(new Vector2((float)s / TubeSides, ring));
                colors.Add(color);
            }
        }

        uint rowA = baseVertex;
        uint rowB = baseVertex + (uint)TubeSides;
        for (int s = 0; s < TubeSides; s++)
        {
            uint sNext = (uint)((s + 1) % TubeSides);
            indices.Add(rowA + (uint)s); indices.Add(rowB + (uint)s); indices.Add(rowB + sNext);
            indices.Add(rowA + (uint)s); indices.Add(rowB + sNext); indices.Add(rowA + sNext);
        }
    }

    private static Color NodeColor(GuidelineNode node, GuidelineStatus status)
    {
        Color baseColor = status switch
        {
            GuidelineStatus.Secured => SecuredColor,
            GuidelineStatus.Severed => SeveredColor,
            _ => HempColor,
        };
        if (node.Fray > 0.01f)
            baseColor = LerpColor(baseColor, FrayColor, Math.Clamp(node.Fray, 0f, 1f));
        if (node.TugWave > 0.01f)
            baseColor = LerpColor(baseColor, TugPulseColor, Math.Clamp(node.TugWave * 0.85f, 0f, 1f));
        return baseColor;
    }

    private static Color LerpColor(Color a, Color b, float t) => new(
        a.R + ((b.R - a.R) * t),
        a.G + ((b.G - a.G) * t),
        a.B + ((b.B - a.B) * t),
        a.A + ((b.A - a.A) * t));
}
