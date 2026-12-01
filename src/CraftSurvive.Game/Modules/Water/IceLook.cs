using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Water;

/// <summary>
/// The ice's look (#11276): one family for every ice the world holds - a frozen lake's or river's surface, a frozen cave
/// pool's, the far field's frozen water and the glaze on an ice cave's formations - through <c>shaders/ice.wgsl</c>.
/// <para>
/// Ice is clear and glossy and has depth. A sheet of ice is drawn as an Engine water surface held still (no ripples, no
/// foam), so it reflects the scene and shows its bed through it, darkening with depth, and the shader adds what is frozen
/// in it (cracks, bubbles) and frost on top. Underground it lights only by what lights it - the lantern, a glow - and never
/// glows by itself. A formation's glaze is a glossy skin over its stone, which shows through colder and coarser.
/// </para>
/// <para>
/// This owns the shared materials (the sheets and the far field's ice) and keeps every glaze material an owner made through
/// it, so a study can put the matte look of #11234 back (<see cref="SetMode"/>) and compare the two in place.
/// </para>
/// </summary>
internal sealed class IceLook : IDisposable
{
    private const string ShaderPath = "shaders/ice.wgsl";
    private const string GlazeKeyword = "GLAZE";

    /// <summary>The matte look before #11276 (#9878, #11234): pale, cold blue, opaque; its glaze a tint on the stone.</summary>
    internal static readonly Color MatteColour = new(0.62f, 0.72f, 0.8f, 1);
    internal const float MatteRoughness = 0.45f;

    // A sheet (linear): its colour over a shallow bed (ice.wgsl ICE_CLEAR), the dark of deep water under it, the metres of
    // ice and water along the view that turn it from one to the other, and how much of the bed shows through thin ice.
    private static readonly Color SheetClear = new(0.3f, 0.48f, 0.6f, 1f);
    private static readonly Color SheetDeep = new(0.025f, 0.06f, 0.085f, 1f);
    private const float SheetDepthMetres = 1.6f;
    private const float SheetOpacity = 0.25f;

    /// <summary>What shows through keeps this share of its light (linear) every <see cref="AbsorptionMetres"/>: ice is a little blue.</summary>
    private static readonly Color Absorption = new(0.7f, 0.85f, 0.93f, 1f);
    private const float AbsorptionMetres = 1.4f;

    /// <summary>The water stage's roughness floor for the sheet; the shader sets its own per pixel.</summary>
    private const float SheetRoughness = 0.05f;

    /// <summary>Held still: no shore foam, the highest foam threshold, no ripple (a flat normal map scaled to nothing).</summary>
    private const float NoShoreline = 0f, NoFoam = 1f, NoRipple = 0f, RippleScaleMetres = 4f;

    /// <summary>
    /// Frost on a sheet (ice.wgsl's coverage, 0..1): a lake's open ice is dusted with frost and blown snow in patches; a
    /// cave pool's, out of the wind and the weather, is nearly clear.
    /// </summary>
    private const float DefaultLakeFrost = 0.35f, CaveFrost = 0.08f;

    /// <summary>The lake's frost now: <see cref="DefaultLakeFrost"/> unless a study sets it (<see cref="SetMode"/> frost:&lt;share&gt;).</summary>
    private float lakeFrost = DefaultLakeFrost;

    /// <summary>The frame's origin is handed to the shader wrapped to this many metres, so a float keeps it to well under a millimetre.</summary>
    private const double OriginWrapMetres = 1024d;

    /// <summary>The far field's ice: what a frozen lake's sheet looks like from kilometres off, darker than the old pale ice and glossier.</summary>
    private static readonly Color FarColour = new(0.3f, 0.42f, 0.5f, 1f);
    private const float FarRoughness = 0.2f;

    // A glaze (ice.wgsl GLAZE): the mip the stone under it is read from, how much stone shows at its thinnest, and its
    // streaks per metre around a piece.
    private const float GlazeStoneMip = 3f, GlazeStoneShows = 0.75f, GlazeStreaks = 2.2f;

    private static readonly Color White = new(1f, 1f, 1f, 1f);

    private readonly IEngineContext engine;
    private readonly WorldFrame frame;
    private RenderResource? sheetShader, glazeShader, flatNormal;
    private Material? lakeSheet, caveSheet, far;
    private (long X, long Z) followed = (long.MinValue, long.MinValue);
    private Vector2 origin;

    /// <summary>Each glaze material made here, with the matte request its owner gave for it and the stone's width in texels.</summary>
    private readonly Dictionary<Material, (MaterialRequest Matte, float Texels)> glazes = [];

    internal IceLook(IEngineContext engine, WorldFrame frame)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
    }

    /// <summary>Whether the ice is drawn as #11276's reflective ice (the default) or #11234's matte ice, for a comparison.</summary>
    internal bool Reflective { get; private set; } = true;

    /// <summary>The frozen surface of a lake or river in the open (the near water's ice).</summary>
    internal Material LakeSheet => lakeSheet ??= World.EngineClock.Time(() => engine.Graphics.CreateMaterial(SheetRequest(lakeFrost)));

    /// <summary>The frozen surface of a cave's pool or lake.</summary>
    internal Material CaveSheet => caveSheet ??= World.EngineClock.Time(() => engine.Graphics.CreateMaterial(SheetRequest(CaveFrost)));

    /// <summary>The far field's frozen water (an opaque heightfield material).</summary>
    internal Material Far => far ??= engine.Graphics.CreateMaterial(FarRequest());

    /// <summary>
    /// A glaze over a formation's stone: <paramref name="matte"/> is the owner's material for it in the matte look (its stone
    /// texture, <paramref name="texels"/> across, and any emission are kept), which the reflective look draws as ice over that
    /// stone. The owner disposes the material, after <see cref="Forget"/>.
    /// </summary>
    internal Material Glaze(MaterialRequest matte, float texels)
    {
        Material material = World.EngineClock.Time(() => engine.Graphics.CreateMaterial(Reflective ? GlazeRequest(matte, texels) : matte));
        glazes[material] = (matte, texels);
        return material;
    }

    internal void Forget(Material material) => glazes.Remove(material);

    /// <summary>Hands the sheets the frame's origin when it moves, so what is frozen in the ice stays where it is in the world.</summary>
    internal void Follow()
    {
        (long ox, _, long oz) = frame.Origin;
        if ((ox, oz) == followed)
        {
            return;
        }

        followed = (ox, oz);
        origin = new((float)Wrap(ox), (float)Wrap(oz));
        if (Reflective)
        {
            Refresh(lakeSheet, lakeFrost);
            Refresh(caveSheet, CaveFrost);
        }
    }

    /// <summary>Draws every ice as reflective (#11276) or matte (#11234), in place; frost:&lt;share&gt; sets a lake's frost (0..1).</summary>
    internal string SetMode(string mode)
    {
        if (mode.StartsWith("frost:", StringComparison.Ordinal)
            && float.TryParse(mode["frost:".Length..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float frost))
        {
            lakeFrost = Math.Clamp(frost, 0f, 1f);
            if (Reflective) Refresh(lakeSheet, lakeFrost);
            return $"ice={Name} lakeFrost={lakeFrost:F2}";
        }

        if (mode is not ("reflective" or "matte"))
        {
            return $"Choose reflective, matte or frost:<share>. ice={Name}";
        }

        bool reflective = mode == "reflective";
        if (reflective != Reflective)
        {
            Reflective = reflective;
            Refresh(lakeSheet, lakeFrost);
            Refresh(caveSheet, CaveFrost);
            if (far is not null) engine.Graphics.UpdateMaterial(new MaterialUpdateRequest(far, FarRequest()));
            foreach ((Material material, (MaterialRequest matte, float texels)) in glazes)
            {
                engine.Graphics.UpdateMaterial(new MaterialUpdateRequest(material, Reflective ? GlazeRequest(matte, texels) : matte));
            }
        }

        return $"ice={Name} glazes={glazes.Count}";
    }

    internal string Name => Reflective ? "reflective" : "matte";

    private static double Wrap(long metres) => ((metres % (long)OriginWrapMetres) + (long)OriginWrapMetres) % (long)OriginWrapMetres;

    private void Refresh(Material? sheet, float frost)
    {
        if (sheet is not null)
        {
            engine.Graphics.UpdateMaterial(new MaterialUpdateRequest(sheet, SheetRequest(frost)));
        }
    }

    private MaterialRequest SheetRequest(float frost)
    {
        if (!Reflective)
        {
            return new MaterialRequest(MatteColour, default(RenderResourceReference), MatteRoughness, White, Vector3.Zero, 0f, false);
        }

        sheetShader ??= engine.Graphics.OpenResource(new RenderResourceRequest(ShaderPath)).Handle;
        flatNormal ??= TerrainAtlasCatalog.OpenTexture(engine, TerrainAtlasCatalog.WaterFlatNormalContentPath);
        return new MaterialRequest(White with { A = SheetOpacity }, default(RenderResourceReference), SheetRoughness, White, Vector3.Zero, 0f, false)
        {
            AlphaMode = MaterialAlphaMode.Blend,
            // A flat normal map of its own, scaled to nothing: the Engine's water adds no ripple (the shader's swell is its own).
            NormalMap = flatNormal,
            NormalScale = NoRipple,
            Water = new MaterialWater(SheetClear, SheetDeep, SheetDepthMetres, NoShoreline, NoFoam, Vector2.Zero, Vector2.Zero, Vector2.Zero,
                RippleScaleMetres, default(RenderResourceReference), default(RenderResourceReference), Absorption, AbsorptionMetres, 0f),
            Shader = new MaterialShader(sheetShader, new Vector4(origin.X, origin.Y, frost, 0f), Vector4.Zero, Vector4.Zero, Vector4.Zero),
        };
    }

    private MaterialRequest FarRequest() => Reflective
        ? new MaterialRequest(FarColour, default, FarRoughness, ColourSpace.White, Vector3.Zero, 0f, false, MaterialAlphaMode.Opaque, 0f)
        : new MaterialRequest(MatteColour, default, MatteRoughness, ColourSpace.White, Vector3.Zero, 0f, false, MaterialAlphaMode.Opaque, 0f);

    /// <summary>The owner's matte material for a formation drawn as ice over its stone: white, glossy, through the glaze stage.</summary>
    private MaterialRequest GlazeRequest(MaterialRequest matte, float texels)
    {
        glazeShader ??= World.EngineClock.Time(() => engine.Graphics.OpenResource(new RenderResourceRequest(ShaderPath) { ShaderKeywords = GlazeKeyword })).Handle;
        return matte with
        {
            Color = White,
            Roughness = SheetRoughness,
            Shader = new MaterialShader(glazeShader, new Vector4(texels, GlazeStoneMip, GlazeStoneShows, GlazeStreaks), Vector4.Zero, Vector4.Zero, Vector4.Zero,
                matte.Texture, default(RenderResourceReference)),
        };
    }

    public void Dispose()
    {
        lakeSheet?.Dispose();
        caveSheet?.Dispose();
        far?.Dispose();
        sheetShader?.Dispose();
        glazeShader?.Dispose();
        flatNormal?.Dispose();
        lakeSheet = caveSheet = far = null;
        sheetShader = glazeShader = flatNormal = null;
        glazes.Clear();
    }
}
