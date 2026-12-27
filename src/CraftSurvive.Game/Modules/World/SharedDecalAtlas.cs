using Rusty.Engine;

namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// Owns the scene's shared projected decal atlas (<c>textures/decals/atlas.png</c> and its emission map),
/// used by dungeon marks (<c>CaveDressing</c>), grass fire scorches/embers (<c>GrassFireLook</c>), and
/// chemistry cast marks (<c>CastLook</c>).
/// </summary>
internal sealed class SharedDecalAtlas : IDisposable
{
    private const string AtlasPath = "textures/decals/atlas.png";
    private const string EmissionPath = "textures/decals/emission.png";

    private readonly IEngineContext engine;
    private RenderResource? atlas;
    private RenderResource? emission;

    internal SharedDecalAtlas(IEngineContext engine)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    internal void Start()
    {
        if (atlas is not null)
        {
            return;
        }

        // Crisp texels up close, as every product texture (the crunch rule).
        atlas = engine.Graphics.OpenResource(new RenderResourceRequest(AtlasPath, TextureFilter.NearestMipmapped, TextureWrap.Clamp)).Handle;
        emission = engine.Graphics.OpenResource(new RenderResourceRequest(EmissionPath, TextureFilter.NearestMipmapped, TextureWrap.Clamp)).Handle;
        engine.CameraView.SetDecalAtlas(new DecalAtlasRequest(atlas, default, emission));
    }

    public void Dispose()
    {
        if (atlas is null && emission is null)
        {
            return;
        }

        engine.CameraView.SetDecalAtlas(default);
        atlas?.Dispose();
        atlas = null;
        emission?.Dispose();
        emission = null;
    }
}
