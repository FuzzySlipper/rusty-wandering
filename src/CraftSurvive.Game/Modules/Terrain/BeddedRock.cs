using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// How a canyon's walls are drawn (#11288): bedded rock, coloured by the beds the canyon cut through. Both bedded rocks
/// draw one calm map (bedded-rock.png, authoring/tools/generators/generate-bedded-rock.py) as one terrain layer, through
/// the bedded rock's shader (bedded-rock.wgsl) with their own palette, so the beds band the wall by the world's height and
/// the wall blends into the ground beside it as any ground does.
/// </summary>
internal static class BeddedRock
{
    internal const string ShaderPath = "shaders/bedded-rock.wgsl";

    /// <summary>The terrain layer both bedded rocks draw.</summary>
    internal const string MapName = "bedded-rock";

    /// <summary>The beds the shaders lay, as the canyon's walls are shaped by them (<see cref="WorldGen.CanyonStrata"/>).</summary>
    internal const float FormationMetres = WorldGen.CanyonStrata.FormationMetres;
    internal const int BedsPerFormation = WorldGen.CanyonStrata.BedsPerFormation, Salt = WorldGen.CanyonStrata.Salt;

    /// <summary>How strongly the beds colour the rock (0 the map's own colour, 1 the beds').</summary>
    internal const float BedStrength = 1f;

    /// <summary>Faint laminations inside a bed: this far apart, metres, and this much darker.</summary>
    internal const float LaminationMetres = 2.2f, LaminationStrength = 0.08f;

    /// <summary>Rock whose surface faces up more than this (normal y) is level: a ledge or a talus top, dusted.</summary>
    internal const float LevelFrom = 0.8f;

    /// <summary>How much darker the parting at a bed's foot is.</summary>
    internal const float PartingDarkness = 0.35f;

    /// <summary>How strongly the grain bends the light on the rock (bedded-rock.wgsl; 0 none).</summary>
    internal const float GrainStrength = 0.22f;

    /// <summary>The map's mean colour (linear), which its detail is read against.</summary>
    internal static readonly Vector3 MapMean = new(0.565f, 0.413f, 0.254f);

    /// <summary>The beds' dust on level rock (linear): a dusty ochre buff (sRGB 184, 156, 118).</summary>
    internal static readonly Vector3 Dust = new(0.479f, 0.332f, 0.181f);

    /// <summary>The beds' palette: a row of eight texels per bedded rock.</summary>
    internal const string PalettePath = "textures/terrain-studies/bedded-rock-palette.png";

    /// <summary>A bedded rock's row in the palette.</summary>
    internal static float PaletteRow(BlockId rock) => rock == BlockId.BeddedLimestone ? 1f : 0f;

    internal static readonly BlockId[] Blocks = [BlockId.BeddedSandstone, BlockId.BeddedLimestone];

    /// <summary>The shader's values for a rock (bedded-rock.wgsl's material.parameters) and the palette.</summary>
    internal static MaterialShader Shader(RenderResource shader, RenderResource palette, BlockId rock) => new(shader,
        new Vector4(FormationMetres, BedsPerFormation, Salt, BedStrength),
        new Vector4(LaminationMetres, LaminationStrength, LevelFrom, PaletteRow(rock)),
        new Vector4(MapMean, PartingDarkness),
        new Vector4(Dust, GrainStrength),
        palette, default(RenderResourceReference));
}
