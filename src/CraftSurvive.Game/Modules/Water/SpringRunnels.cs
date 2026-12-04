using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Horizon;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Water;

/// <summary>
/// A spring's water on the ground (#11352): a look, as the caves' floor flows are (#11277), not a body of water the water's rule
/// knows. Each spring in the near ground draws one thin glossy film: over its grotto's floor at the water's height, out through
/// the grotto's mouth, and along its runnel to its river (or downhill, for a spring with no mapped stream), each section a metre
/// apart laid on the walked ground and running the way the water runs, under cave-stream.wgsl. Built from the plan alone, for
/// springs whose systems are built already, so asking never builds a system on the update.
/// </summary>
internal sealed class SpringRunnels : IDisposable
{
    private const string ShaderPath = "shaders/cave-stream.wgsl";

    /// <summary>How far apart the springs are gathered again as the player moves, metres.</summary>
    private const double GatherStepMetres = 32;

    /// <summary>How far a spring's film is drawn from the player, metres.</summary>
    private const double DrawnMetres = 240;

    /// <summary>A section of film every this many metres along the water's way, and how far over the ground it lies.</summary>
    private const double SectionMetres = 1;
    private const float Lift = 0.06f;

    /// <summary>The film's width where the water rises, and where it joins its river (metres).</summary>
    private const float RiseWidth = 1.4f, MouthWidth = 0.7f;

    /// <summary>How fast the water runs (metres a second) on the flat and on a slope.</summary>
    private const float FlatRun = 0.35f, SteepRun = 1.1f;

    /// <summary>A rise pool's radius (metres) and how many sides its round has.</summary>
    private const double PoolRadius = 1.6;
    private const int PoolSides = 14;

    /// <summary>The film fades in over this many metres at its start and out at its end.</summary>
    private const double FadeMetres = 2;

    // The look (linear): a clear, glossy film over the ground, covering this much of what it lies on.
    private static readonly Color Film = new(0.16f, 0.21f, 0.22f, 0.55f);
    private const float Roughness = 0.05f;
    private static readonly Vector4 Settings = new(0f, 5f, 1f, 0.4f);

    private readonly IEngineContext engine;
    private readonly WorldFrame frame;
    private readonly Func<PlannedUnderground> plan;
    private readonly Func<double, double, double> groundTop;
    private readonly Dictionary<string, Built> cache = [];
    private readonly List<Built> standing = [];
    private readonly List<Built> retired = [];
    private (double X, double Z) gatheredAt = (double.NaN, double.NaN);
    private RenderResource? shader, ripples;
    private Material? material;

    private sealed record Built(string Id, MeshResource Mesh, Appearance Appearance, Vector3 Anchor);

    /// <param name="groundTop">The walked ground's drawn top at a point, world metres.</param>
    internal SpringRunnels(IEngineContext engine, WorldFrame frame, Func<PlannedUnderground> plan, Func<double, double, double> groundTop)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
        this.groundTop = groundTop ?? throw new ArgumentNullException(nameof(groundTop));
    }

    /// <summary>Whether springs' water is drawn (a study's before and after; on by default).</summary>
    internal static bool Shown { get; set; } = true;

    /// <summary>Gathers the springs in the near ground again once the player has moved far enough, building any new one's film.</summary>
    internal void Follow(Vector3 player)
    {
        if (!double.IsNaN(gatheredAt.X) && Math.Max(Math.Abs(player.X - gatheredAt.X), Math.Abs(player.Z - gatheredAt.Z)) < GatherStepMetres)
        {
            return;
        }

        gatheredAt = (player.X, player.Z);
        HashSet<string> keep = [];
        standing.Clear();
        if (Shown)
        {
            PlannedUnderground underground = plan();
            // The systems' springs, then the deep drains' resurgences (#11290).
            IEnumerable<(string Id, UndergroundSpring? Spring)> near = underground.SystemsNearIfBuilt(player.X, player.Z, DrawnMetres)
                .Select(system => (system.Id, system.Spring))
                .Concat(underground.ResurgencesNearIfBuilt(player.X, player.Z, DrawnMetres).Select(r => (r.Id, (UndergroundSpring?)r.Spring)));
            foreach ((string id, UndergroundSpring? found) in near)
            {
                // A spring with no grotto has its rise pool whether or not its water runs anywhere (R11352-2).
                if (found is not UndergroundSpring spring || (spring.Runnel.Count < 2 && spring.Grotto is not null)) continue;
                if (Math.Max(Math.Abs(spring.X - player.X), Math.Abs(spring.Z - player.Z)) > DrawnMetres) continue;
                keep.Add(id);
                if (!cache.TryGetValue(id, out Built? built))
                {
                    if (Build(id, spring) is not Built made) continue;
                    cache[id] = built = made;
                }

                standing.Add(built);
            }
        }

        foreach (string id in cache.Keys.Where(id => !keep.Contains(id)).ToList())
        {
            retired.Add(cache[id]);
            cache.Remove(id);
        }
    }

    internal IEnumerable<AppearanceFact> Facts => standing.Take((int)ProductIds.SpringRunnelLimit).Select((built, index) =>
        new AppearanceFact(ProductIds.SpringRunnelBase + (ulong)index, false, 0,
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

    internal string Readout() => string.Create(CultureInfo.InvariantCulture, $"springs={standing.Count}");

    /// <summary>
    /// One spring's film, relative to its rising: the grotto's floor at the water's height (from its back to the spring), then the
    /// runnel on the ground. Null where it has nothing to draw.
    /// </summary>
    private Built? Build(string id, UndergroundSpring spring)
    {
        // The water's way, a section a metre: level in the grotto, then on the ground.
        List<(double X, double Z, double Y)> way = [];
        if (spring.Grotto is UndergroundGrotto grotto)
        {
            double backX = grotto.FaceX + (grotto.DirX * (grotto.Length - 1)), backZ = grotto.FaceZ + (grotto.DirZ * (grotto.Length - 1));
            AddLine(way, backX, backZ, spring.X, spring.Z, (_, _) => grotto.FloorY);
        }

        for (int i = 0; i + 1 < spring.Runnel.Count; i++)
        {
            (double ax, double az) = spring.Runnel[i];
            (double bx, double bz) = spring.Runnel[i + 1];
            if (spring.Grotto is not null && i == 0) continue;
            AddLine(way, ax, az, bx, bz, (x, z) => groundTop(x, z));
        }

        if (way.Count < 2 && spring.Grotto is not null) return null;
        // A rise pool with no outlet (R11352-2): the pool alone, no ribbon.
        if (way.Count < 2) way.Clear();
        Vector3 anchor = new((float)spring.X, (float)spring.Y, (float)spring.Z);
        List<Vector3> positions = [];
        List<Vector3> normals = [];
        List<Vector2> uvs = [];
        List<Color> colours = [];
        List<uint> indices = [];
        double length = (way.Count - 1) * SectionMetres;
        for (int i = 0; i < way.Count; i++)
        {
            (double x, double z, double y) = way[i];
            (double px, double pz, double py) = way[Math.Max(0, i - 1)];
            (double nx, double nz, double ny) = way[Math.Min(way.Count - 1, i + 1)];
            Vector2 along = Vector2.Normalize(new Vector2((float)(nx - px), (float)(nz - pz)) + new Vector2(1e-5f, 0f));
            Vector2 across = new(-along.Y, along.X);
            double t = i * SectionMetres;
            float width = (RiseWidth + ((MouthWidth - RiseWidth) * (float)(t / Math.Max(1, length)))) * spring.Scale;
            float fall = (float)Math.Clamp(-(ny - py) / (2 * SectionMetres), 0, 1);
            Vector2 current = along * (FlatRun + ((SteepRun - FlatRun) * fall));
            float alpha = (float)Math.Clamp(Math.Min(t, length - t) / FadeMetres, 0, 1);
            foreach (float side in (ReadOnlySpan<float>)[-0.5f, 0.5f])
            {
                double sx = x + (across.X * width * side), sz = z + (across.Y * width * side);
                // Level water in the grotto; on the ground, each side on the ground under it.
                double sy = spring.Grotto is not null && i < GrottoSections(spring) ? y : Math.Max(y, groundTop(sx, sz)) - Math.Max(0, groundTop(sx, sz) - y - 0.5);
                positions.Add(new Vector3((float)(sx - anchor.X), (float)(sy + Lift - anchor.Y), (float)(sz - anchor.Z)));
                normals.Add(Vector3.UnitY);
                uvs.Add(current);
                colours.Add(new Color(1f, 1f, 1f, alpha));
            }
        }

        for (int i = 0; i + 1 < way.Count; i++)
        {
            uint a = (uint)(i * 2), b = a + 1, c = a + 2, d = a + 3;
            indices.AddRange([a, c, b, b, c, d]);
        }

        // A spring with no grotto wells up in a small round pool at its rising, the runnel leaving it.
        if (spring.Grotto is null)
        {
            uint centre = (uint)positions.Count;
            double poolY = groundTop(spring.X, spring.Z);
            positions.Add(new Vector3(0f, (float)(poolY + Lift - anchor.Y), 0f));
            normals.Add(Vector3.UnitY);
            uvs.Add(Vector2.Zero);
            colours.Add(new Color(1f, 1f, 1f, 1f));
            for (int k = 0; k < PoolSides; k++)
            {
                double angle = k * Math.Tau / PoolSides;
                double px = spring.X + (Math.Cos(angle) * PoolRadius * spring.Scale), pz = spring.Z + (Math.Sin(angle) * PoolRadius * spring.Scale);
                positions.Add(new Vector3((float)(px - anchor.X), (float)(Math.Max(poolY, groundTop(px, pz) - 0.3) + Lift - anchor.Y), (float)(pz - anchor.Z)));
                normals.Add(Vector3.UnitY);
                // The water wells out from the middle: its current runs outward, slowly.
                uvs.Add(new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)) * FlatRun * 0.5f);
                colours.Add(new Color(1f, 1f, 1f, 0.6f));
            }

            for (int k = 0; k < PoolSides; k++)
            {
                indices.AddRange([centre, centre + 1 + (uint)((k + 1) % PoolSides), centre + 1 + (uint)k]);
            }
        }

        MeshResourceCreateRequest request = new(positions.ToArray(), normals.ToArray(), uvs.ToArray(), colours.ToArray(), indices.ToArray(),
            new[] { new MeshGroup(0, 0, (uint)indices.Count) }, new[] { new MeshMaterialBinding(0, Material()) });
        MeshResource mesh = EngineClock.Time(() => engine.Graphics.CreateMeshResource(request));
        Appearance appearance = EngineClock.Time(() => engine.Graphics.CreateMeshAppearance(mesh));
        return new Built(id, mesh, appearance, anchor);
    }

    /// <summary>How many of a spring's sections lie in its grotto (level water).</summary>
    private static int GrottoSections(UndergroundSpring spring) =>
        spring.Grotto is UndergroundGrotto g ? (int)Math.Ceiling(Distance(g.FaceX + (g.DirX * (g.Length - 1)), g.FaceZ + (g.DirZ * (g.Length - 1)), spring.X, spring.Z) / SectionMetres) : 0;

    private static double Distance(double ax, double az, double bx, double bz) => Math.Sqrt(((bx - ax) * (bx - ax)) + ((bz - az) * (bz - az)));

    /// <summary>Adds sections a metre apart from one point to the next (the first point only where the way is empty).</summary>
    private static void AddLine(List<(double X, double Z, double Y)> way, double ax, double az, double bx, double bz, Func<double, double, double> height)
    {
        double run = Distance(ax, az, bx, bz);
        int steps = Math.Max(1, (int)Math.Ceiling(run / SectionMetres));
        for (int n = way.Count == 0 ? 0 : 1; n <= steps; n++)
        {
            double x = ax + ((bx - ax) * n / steps), z = az + ((bz - az) * n / steps);
            way.Add((x, z, height(x, z)));
        }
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
        foreach (Built built in cache.Values.Concat(retired))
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
