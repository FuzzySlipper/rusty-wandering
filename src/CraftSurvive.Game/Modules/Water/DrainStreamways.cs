using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Water;

/// <summary>
/// A deep drain's water (#11290): a look, as the caves' floor flows (#11277) and the springs' runnels (#11352) are, not a body of
/// water the water's rule knows. Each carved stretch near the player draws one thin glossy film over its streamway's level
/// floor, a section every few metres along its passage, running downstream toward the resurgence and faster for a larger
/// drain, under cave-stream.wgsl. Built from the plan alone, for stretches the ground about them has carried already, so asking
/// never builds a stretch on the update.
/// </summary>
internal sealed class DrainStreamways : IDisposable
{
    private const string ShaderPath = "shaders/cave-stream.wgsl";

    /// <summary>How far apart the stretches are gathered again as the player moves, metres.</summary>
    private const double GatherStepMetres = 24;

    /// <summary>How far a stretch's film is drawn from the player across, and above or below, metres.</summary>
    private const double DrawnMetres = 200, DrawnUpDownMetres = 60;

    /// <summary>How far over the floor the film lies (metres), so it never sinks into it.</summary>
    private const float Lift = 0.08f;

    /// <summary>The film's half width against the floor's, the floor being where the streamway's section meets its level floor.</summary>
    private const float FloorShare = 0.7f;

    /// <summary>How fast the water runs (metres a second): the least, and how much faster each time the drain's flow (plus one) doubles.</summary>
    private const float SlowestRun = 0.35f, RunPerDoubling = 0.15f, FastestRun = 1.2f;

    // The look (linear): a dark, cold film over the floor, glossy, as the caves' streams are.
    private static readonly Color Film = new(0.1f, 0.13f, 0.14f, 0.5f);
    private const float Roughness = 0.06f;
    private static readonly Vector4 Settings = new(0f, 5f, 1f, 0.4f);

    private sealed record Built(int Node, MeshResource Mesh, Appearance Appearance, Vector3 Anchor);

    private readonly IEngineContext engine;
    private readonly WorldFrame frame;
    private readonly Func<PlannedUnderground> plan;
    private readonly Dictionary<int, Built?> cache = [];
    private readonly List<Built> standing = [];
    private readonly List<Built> retired = [];
    private Vector3 gatheredAt = new(float.NaN);
    private bool gatheredShown;
    private RenderResource? shader, ripples;
    private Material? material;

    internal DrainStreamways(IEngineContext engine, WorldFrame frame, Func<PlannedUnderground> plan)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
    }

    /// <summary>Whether the drains' water is drawn (a study's before and after; on by default).</summary>
    internal static bool Shown { get; set; } = true;

    /// <summary>Gathers the stretches near the player again once they have moved far enough, building any new one's film.</summary>
    internal void Follow(Vector3 player)
    {
        if (gatheredShown == Shown && !float.IsNaN(gatheredAt.X) && Math.Max(Math.Abs(player.X - gatheredAt.X), Math.Max(Math.Abs(player.Y - gatheredAt.Y), Math.Abs(player.Z - gatheredAt.Z))) < GatherStepMetres)
        {
            return;
        }

        gatheredAt = player;
        gatheredShown = Shown;
        HashSet<int> keep = [];
        standing.Clear();
        if (Shown)
        {
            foreach ((int node, float flow, IReadOnlyList<CaveTendril> tendrils) in plan().DrainStretchesNearIfBuilt(player.X, player.Z, DrawnMetres))
            {
                if (tendrils.Count == 0 || tendrils.All(t => Math.Abs(t.Path[0].Y - player.Y) > DrawnUpDownMetres && Math.Abs(t.Path[^1].Y - player.Y) > DrawnUpDownMetres)) continue;
                keep.Add(node);
                if (!cache.TryGetValue(node, out Built? built))
                {
                    cache[node] = built = Build(node, flow, tendrils);
                }

                if (built is not null) standing.Add(built);
            }
        }

        foreach (int node in cache.Keys.Where(node => !keep.Contains(node)).ToList())
        {
            if (cache[node] is Built built) retired.Add(built);
            cache.Remove(node);
        }
    }

    internal IEnumerable<AppearanceFact> Facts => standing.Take((int)ProductIds.DrainStreamwayLimit).Select((built, index) =>
        new AppearanceFact(ProductIds.DrainStreamwayBase + (ulong)index, false, 0,
            new Transform(frame.ToLocal(built.Anchor.X, built.Anchor.Y, built.Anchor.Z), Quaternion.Identity, Vector3.One),
            built.Appearance, true, RenderLayer.Scene, ShadowCasting.None));

    /// <summary>After an appearance snapshot: films no longer drawn may be disposed.</summary>
    internal void AfterAppearanceSnapshot()
    {
        foreach (Built built in retired)
        {
            built.Appearance.Dispose();
            built.Mesh.Dispose();
        }

        retired.Clear();
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"drains={standing.Count}{(standing.Count > 0 ? $" nearest={standing.MinBy(b => Vector3.DistanceSquared(b.Anchor, gatheredAt))!.Anchor:F1}" : "")}");

    /// <summary>A stretch's film relative to its first point: each piece of its passage, its floor's two edges at every path point.</summary>
    private Built? Build(int node, float flow, IReadOnlyList<CaveTendril> tendrils)
    {
        float scale = DeepDrainPassages.Scale;
        float floorBelow = CavePlacement.TendrilFloorBelowCentre * scale;
        float halfWidth = CavePlacement.TendrilHalfWidth * scale, halfHeight = CavePlacement.TendrilHalfHeight * scale;
        float half = FloorShare * halfWidth * MathF.Sqrt(Math.Max(0f, 1f - ((floorBelow / halfHeight) * (floorBelow / halfHeight))));
        float run = Math.Min(FastestRun, SlowestRun + (RunPerDoubling * MathF.Log2(1f + flow)));
        Vector3 anchor = tendrils[0].Path[0] - new Vector3(0f, floorBelow, 0f);
        List<Vector3> positions = [];
        List<Vector3> normals = [];
        List<Vector2> uvs = [];
        List<Color> colours = [];
        List<uint> indices = [];
        foreach (CaveTendril tendril in tendrils)
        {
            IReadOnlyList<Vector3> path = tendril.Path;
            if (path.Count < 2) continue;
            uint first = (uint)positions.Count;
            for (int i = 0; i < path.Count; i++)
            {
                Vector3 along3 = path[Math.Min(path.Count - 1, i + 1)] - path[Math.Max(0, i - 1)];
                Vector2 along = Vector2.Normalize(new Vector2(along3.X, along3.Z) + new Vector2(1e-5f, 0f));
                Vector2 across = new(-along.Y, along.X);
                Vector3 floor = path[i] - new Vector3(0f, floorBelow - Lift, 0f);
                foreach (float side in (ReadOnlySpan<float>)[-1f, 1f])
                {
                    positions.Add(new Vector3(floor.X + (across.X * half * side), floor.Y, floor.Z + (across.Y * half * side)) - anchor);
                    normals.Add(Vector3.UnitY);
                    uvs.Add(along * run);
                    colours.Add(new Color(1f, 1f, 1f, 1f));
                }
            }

            for (int i = 0; i + 1 < path.Count; i++)
            {
                uint a = first + (uint)(i * 2), b = a + 1, c = a + 2, d = a + 3;
                indices.AddRange([a, b, c, b, d, c]);
            }
        }

        if (indices.Count == 0) return null;
        MeshResourceCreateRequest request = new(positions.ToArray(), normals.ToArray(), uvs.ToArray(), colours.ToArray(), indices.ToArray(),
            new[] { new MeshGroup(0, 0, (uint)indices.Count) }, new[] { new MeshMaterialBinding(0, Material()) });
        MeshResource mesh = EngineClock.Time(() => engine.Graphics.CreateMeshResource(request));
        Appearance appearance = EngineClock.Time(() => engine.Graphics.CreateMeshAppearance(mesh));
        return new Built(node, mesh, appearance, anchor);
    }

    private Material Material()
    {
        if (material is not null) return material;
        shader = engine.Graphics.OpenResource(new RenderResourceRequest(ShaderPath)).Handle;
        ripples = TerrainAtlasCatalog.OpenTexture(engine, TerrainAtlasCatalog.WaterRipplesContentPath);
        material = EngineClock.Time(() => engine.Graphics.CreateMaterial(new MaterialRequest(Film, default(RenderResourceReference), Roughness,
            new Color(1f, 1f, 1f, 1f), Vector3.Zero, 0f, false)
        {
            AlphaMode = MaterialAlphaMode.Blend,
            Shader = new MaterialShader(shader!, Settings, Vector4.Zero, Vector4.Zero, Vector4.Zero, default(RenderResourceReference), ripples!),
        }));
        return material;
    }

    public void Dispose()
    {
        foreach (Built built in cache.Values.OfType<Built>().Concat(retired))
        {
            built.Appearance.Dispose();
            built.Mesh.Dispose();
        }

        cache.Clear();
        retired.Clear();
        standing.Clear();
        material?.Dispose();
        shader?.Dispose();
        ripples?.Dispose();
    }
}
