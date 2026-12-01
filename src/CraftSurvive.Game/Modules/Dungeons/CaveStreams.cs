using System.Numerics;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// Water running over a cave's floors (#11277; Patch, 2026-12-01: "slow moving active water flows over floors as an aesthetic
/// touch not necessarily as simulation"): in a cave whose streams still run, a thin sheet of shallow water lies on the
/// floor of each water cell its stream ran through (<see cref="StreamFloor"/>), running the way the stream ran, toward
/// the spring. It is a glossy blended film under <c>cave-stream.wgsl</c>: strong ripples and pale streaks carried along by
/// the current in the mesh's uv, so the lantern's light shows it moving (Patch, 2026-12-02: the first, subtler look showed no
/// movement). It is drawn, not walked or swum: a film a few centimetres deep.
/// </summary>
internal sealed class CaveStreams : IDisposable
{
    private const string ShaderPath = "shaders/cave-stream.wgsl";

    /// <summary>How far over the floor the sheet lies (metres), so it never sinks into it.</summary>
    private const float Lift = 0.08f;

    /// <summary>The sheet fades in over this many sample rows from an edge of the stream.</summary>
    private const float EdgeFadeRows = 2f;

    /// <summary>How fast the water runs (metres a second): the slowest stream, and the strongest.</summary>
    private const float SlowestRun = 0.3f, FastestRun = 0.9f;

    // The look (linear): a dark, cold film over the floor, glossy, covering this much of what it lies on.
    private static readonly Color Film = new(0.1f, 0.13f, 0.14f, 0.5f);
    private const float Roughness = 0.06f;

    /// <summary>Whether the caves dressed from now run with water over their floors (a study's before and after; on by default).</summary>
    internal static bool Shown { get; set; } = true;

    /// <summary>
    /// The look's settings (cave-stream.wgsl's first vector): a study's view (0 the look), the ripples' strength, the
    /// streaks' strength and where they begin. A study tunes them live on every drawn stream (<see cref="Tune"/>).
    /// </summary>
    private static Vector4 settings = new(0f, 5f, 1f, 0.4f);

    /// <summary>The streams drawn now, so a study's settings reach them all.</summary>
    private static readonly HashSet<CaveStreams> Drawn = [];

    /// <summary>Sets the look's settings on every drawn stream and those drawn later (a study's; they hold until the runtime restarts).</summary>
    internal static string Tune(float? view, float? ripples, float? streaks, float? streaksFrom)
    {
        settings = new Vector4(view ?? settings.X, ripples ?? settings.Y, streaks ?? settings.Z, streaksFrom ?? settings.W);
        foreach (CaveStreams streams in Drawn)
        {
            if (streams.material is Material drawn)
            {
                streams.engine.Graphics.UpdateMaterial(new MaterialUpdateRequest(drawn, streams.Request()));
            }
        }

        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"streams view={settings.X:F0} ripples={settings.Y:F2} streaks={settings.Z:F2} from={settings.W:F2} drawn={Drawn.Count}");
    }

    private readonly IEngineContext engine;
    private RenderResource? shader, ripples;
    private Material? material;

    internal CaveStreams(IEngineContext engine) => this.engine = engine ?? throw new ArgumentNullException(nameof(engine));

    /// <summary>The sheet over every running floor, as one mesh in the separate space's frame; null where none runs.</summary>
    internal MeshResourceCreateRequest? Request(IReadOnlyList<StreamFloor> floors)
    {
        if (floors.Count == 0)
        {
            return null;
        }

        // Which cells run, so a sheet fades out only at an edge no running cell continues past.
        HashSet<(int X, int Z, int Y)> running = [.. floors.Select(Key)];
        List<Vector3> positions = [];
        List<Vector3> normals = [];
        List<Vector2> uvs = [];
        List<Color> colours = [];
        List<uint> indices = [];
        const int n = StreamFloor.Samples;
        foreach (StreamFloor floor in floors)
        {
            (int cx, int cz, int cy) = Key(floor);
            Vector2 current = floor.Way * (SlowestRun + ((FastestRun - SlowestRun) * Math.Clamp(floor.Flow, 0f, 1f)));
            uint first = (uint)positions.Count;
            for (int j = 0; j < n; j++)
            {
                for (int i = 0; i < n; i++)
                {
                    float h = floor.Heights[(j * n) + i];
                    float y = float.IsNaN(h) ? floor.Corner.Y : h;
                    positions.Add(DungeonSpace.InSession(floor.Corner with { X = floor.Corner.X + (i * StreamFloor.Step), Y = y + Lift, Z = floor.Corner.Z + (j * StreamFloor.Step) }));
                    normals.Add(Vector3.UnitY);
                    uvs.Add(current);
                    // Fades out over the two sample rows nearest an edge of the stream, and at a wall's foot.
                    float fromEdge = MathF.Min(
                        MathF.Min(Runs(running, cx - 1, cz, cy) ? n : i, Runs(running, cx + 1, cz, cy) ? n : n - 1 - i),
                        MathF.Min(Runs(running, cx, cz - 1, cy) ? n : j, Runs(running, cx, cz + 1, cy) ? n : n - 1 - j));
                    colours.Add(new Color(1f, 1f, 1f, float.IsNaN(h) ? 0f : Math.Clamp(fromEdge / EdgeFadeRows, 0f, 1f)));
                }
            }

            for (int j = 0; j < n - 1; j++)
            {
                for (int i = 0; i < n - 1; i++)
                {
                    int a = (j * n) + i, b = a + 1, c = a + n, d = c + 1;
                    if (new[] { a, b, c, d }.Any(k => float.IsNaN(floor.Heights[k])))
                    {
                        continue;
                    }

                    indices.AddRange([first + (uint)a, first + (uint)c, first + (uint)b, first + (uint)b, first + (uint)c, first + (uint)d]);
                }
            }
        }

        if (indices.Count == 0)
        {
            return null;
        }

        return new MeshResourceCreateRequest(positions.ToArray(), normals.ToArray(), uvs.ToArray(), colours.ToArray(), indices.ToArray(),
            new[] { new MeshGroup(0, 0, (uint)indices.Count) }, new[] { new MeshMaterialBinding(0, Material()) });
    }

    private static (int X, int Z, int Y) Key(StreamFloor floor) =>
        ((int)MathF.Round(floor.Corner.X / (StreamFloor.Step * (StreamFloor.Samples - 1))),
            (int)MathF.Round(floor.Corner.Z / (StreamFloor.Step * (StreamFloor.Samples - 1))),
            (int)MathF.Floor(floor.Corner.Y / (StreamFloor.Step * (StreamFloor.Samples - 1))));

    /// <summary>Whether a running cell lies beside one, at its height or a step up or down.</summary>
    private static bool Runs(HashSet<(int X, int Z, int Y)> running, int x, int z, int y) =>
        running.Contains((x, z, y)) || running.Contains((x, z, y - 1)) || running.Contains((x, z, y + 1));

    private Material Material()
    {
        if (material is not null)
        {
            return material;
        }

        shader = engine.Graphics.OpenResource(new RenderResourceRequest(ShaderPath)).Handle;
        ripples = TerrainAtlasCatalog.OpenTexture(engine, TerrainAtlasCatalog.WaterRipplesContentPath);
        material = World.EngineClock.Time(() => engine.Graphics.CreateMaterial(Request()));
        Drawn.Add(this);
        return material;
    }

    /// <summary>
    /// A plain blended film, not the Engine's water surface: a few centimetres of water need no depth tint or view of the
    /// scene behind, and the water stage's opacity, which grows with the view's slant, made the film come and go as the
    /// eye moved. The shader sets how much it covers itself; the ripple map is bound as its own second map.
    /// </summary>
    private MaterialRequest Request() => new MaterialRequest(Film, default(RenderResourceReference), Roughness, new Color(1f, 1f, 1f, 1f), Vector3.Zero, 0f, false)
    {
        AlphaMode = MaterialAlphaMode.Blend,
        Shader = new MaterialShader(shader!, settings, Vector4.Zero, Vector4.Zero, Vector4.Zero, default(RenderResourceReference), ripples!),
    };

    public void Dispose()
    {
        Drawn.Remove(this);
        material?.Dispose();
        shader?.Dispose();
        ripples?.Dispose();
    }
}
