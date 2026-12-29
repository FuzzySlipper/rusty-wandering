using System.Numerics;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Water;

/// <summary>
/// The near and far inland water's look (#12715): rivers, lakes, floods, and calm fallback sea drawn with the
/// Engine's <see cref="MaterialWater"/> (depth absorption, refraction, dual scrolling ripples, shore foam)
/// layered with <c>shaders/water-flow.wgsl</c> for flow-advected river ripples and rapids foam. Open-sea waves
/// are drawn by <c>engine.Ocean</c> (<see cref="WorldOcean"/>), not displaced here.
/// </summary>
internal sealed class WaterVisualMaterial : IDisposable
{
    private const string ShaderPath = "shaders/water-flow.wgsl";
    private const float SurfaceRoughness = 0.08f;
    private const float ShallowOpacity = 0.16f;
    private const float FlowNormalScale = 0.45f;
    private const float BaselineNormalScale = 0.50f;
    private const float FlowShorelineWidth = 0.14f;
    private const float FlowFoamThreshold = 0.72f;
    private static readonly Color White = new(1, 1, 1, 1);

    /// <summary>Comparison modes, each a keyword variant of the flowing water shader.</summary>
    private static readonly (string Name, string Keyword)[] Modes = [("flow", ""), ("velocity", "VELOCITY"), ("baseline", "BASELINE")];

    /// <summary>The far heightfield's water channel variant (reads current from <c>surface.product_data.xy</c>).</summary>
    private const string FarKeyword = "FAR";

    private readonly IEngineContext engine;
    private readonly WorldFrame frame;
    private readonly RenderResource foam, ripples, farShader;
    private RenderResource shader;
    private int mode;
    private (long X, long Z) appliedOrigin;

    internal WaterVisualMaterial(IEngineContext engine, WorldFrame frame)
    {
        this.engine = engine;
        this.frame = frame;
        appliedOrigin = (frame.Origin.X, frame.Origin.Z);
        foam = TerrainAtlasCatalog.OpenTexture(engine, TerrainAtlasCatalog.WaterFoamContentPath);
        ripples = TerrainAtlasCatalog.OpenTexture(engine, TerrainAtlasCatalog.WaterRipplesContentPath);
        shader = Open(mode);
        farShader = engine.Graphics.OpenResource(new RenderResourceRequest(ShaderPath) { ShaderKeywords = FarKeyword }).Handle;
        Material = engine.Graphics.CreateMaterial(Request());
        FarMaterial = engine.Graphics.CreateMaterial(FarRequest());
    }

    internal Material Material { get; }

    /// <summary>The far field's water channel material (#11496, #12715): shares the same MaterialWater absorption and refraction.</summary>
    internal Material FarMaterial { get; }

    internal string Mode => Modes[mode].Name;

    internal string SetMode(string value)
    {
        string lower = value.ToLowerInvariant();
        if (lower is "waves" or "gerstner") lower = "flow";
        int selected = Array.FindIndex(Modes, m => m.Name == lower);
        if (selected < 0) return "Choose flow, velocity or baseline.";
        if (selected != mode)
        {
            RenderResource old = shader;
            shader = Open(selected);
            mode = selected;
            Refresh();
            old.Dispose();
        }

        return $"waterVisual={Mode}";
    }

    /// <summary>Updates the shader's world-origin anchor when the spatial session rebases so flow ripples stay anchored in world space.</summary>
    internal void FollowOrigin()
    {
        (long X, long Z) origin = (frame.Origin.X, frame.Origin.Z);
        if (origin == appliedOrigin) return;
        appliedOrigin = origin;
        Refresh();
    }

    private RenderResource Open(int index) => engine.Graphics.OpenResource(Modes[index].Keyword.Length == 0
        ? new RenderResourceRequest(ShaderPath)
        : new RenderResourceRequest(ShaderPath) { ShaderKeywords = Modes[index].Keyword }).Handle;

    private bool Baseline => Modes[mode].Keyword == "BASELINE";

    private Vector4 OriginParameter => new((float)appliedOrigin.X, (float)appliedOrigin.Z, 0f, 0f);

    private MaterialRequest Request() => new(White with { A = ShallowOpacity },
        default(RenderResourceReference), SurfaceRoughness, White, Vector3.Zero, 0, false)
    {
        AlphaMode = MaterialAlphaMode.Blend,
        NormalMap = ripples,
        NormalScale = Baseline ? BaselineNormalScale : FlowNormalScale,
        Water = Baseline
            ? TerrainAtlasCatalog.WaterLook(foam, ripples)
            : TerrainAtlasCatalog.WaterLook(foam, ripples) with
            {
                ShorelineWidth = FlowShorelineWidth,
                FoamThreshold = FlowFoamThreshold,
            },
        Shader = new MaterialShader(shader, OriginParameter, Vector4.Zero, Vector4.Zero, Vector4.Zero),
    };

    private MaterialRequest FarRequest() => new(White with { A = ShallowOpacity },
        default(RenderResourceReference), SurfaceRoughness, White, Vector3.Zero, 0, false)
    {
        AlphaMode = MaterialAlphaMode.Blend,
        NormalMap = ripples,
        NormalScale = FlowNormalScale,
        Water = TerrainAtlasCatalog.WaterLook(foam, ripples) with
        {
            ShorelineWidth = FlowShorelineWidth,
            FoamThreshold = FlowFoamThreshold,
        },
        Shader = new MaterialShader(farShader, OriginParameter, Vector4.Zero, Vector4.Zero, Vector4.Zero),
    };

    private void Refresh()
    {
        engine.Graphics.UpdateMaterial(new MaterialUpdateRequest(Material, Request()));
        engine.Graphics.UpdateMaterial(new MaterialUpdateRequest(FarMaterial, FarRequest()));
    }

    public void Dispose()
    {
        Material.Dispose();
        FarMaterial.Dispose();
        shader.Dispose();
        farShader.Dispose();
        ripples.Dispose();
        foam.Dispose();
    }
}
