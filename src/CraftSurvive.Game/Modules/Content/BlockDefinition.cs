namespace CraftSurvive.Game.Modules.Content;

/// <summary>How a block's faces are drawn, which decides its Engine alpha mode.</summary>
internal enum BlockTransparency
{
    /// <summary>Fully opaque; the surface hides what is behind it.</summary>
    Opaque,

    /// <summary>Hard-edged holes, used for leaves; drawn with an alpha mask.</summary>
    Cutout,

    /// <summary>Partially transparent, used for water and glass.</summary>
    Translucent,
}

/// <summary>
/// Named material hardness tiers (#11289): a modification action must meet or exceed a cell's hardness
/// to alter it. Natural stone yields to an ordinary pick; Ancient masonry and bedrock never yield.
/// </summary>
internal static class MaterialHardness
{
    /// <summary>Air, water, and freely replaceable cells.</summary>
    internal const float None = 0f;

    /// <summary>Loose soils, turf, sand, gravel, mud, snow, glass, and lamps.</summary>
    internal const float Soft = 1f;

    /// <summary>Timber, planks, tree cores, breakdown rubble, and moonmilk.</summary>
    internal const float Timber = 2f;

    /// <summary>Natural stone, cave rock, cobblestone, brick, and street paving.</summary>
    internal const float Stone = 3f;

    /// <summary>Bedrock and Ancient masonry (tower walls, ruin kit stone, sealed gate shells): no tool overcomes this.</summary>
    internal const float Unbreakable = float.PositiveInfinity;
}

/// <summary>
/// One block's product meaning. The atlas catalog projects these facts onto the
/// Engine's authored-material fields, so this is the single place a block's
/// behaviour is declared rather than a parallel model beside the Engine's.
/// Properties that later slices read - replaceability, blast resistance, hardness, light
/// attenuation, whether a face can be climbed - are declared here from the start instead of
/// appearing as scattered constants the first time a slice needs them.
/// </summary>
internal readonly record struct BlockDefinition(
    BlockId Id,
    string Name,
    string BaseRegion,
    string? TopRegion,
    BlockTransparency Transparency,
    bool Solid,
    bool Collidable,
    bool Occludes,
    bool Replaceable,
    float BlastResistance,
    float LightEmission,
    float LightAttenuation,
    bool Climbable = false,
    float Hardness = MaterialHardness.Soft)
{
    /// <summary>The world's material slot for this block.</summary>
    internal ushort Slot => (ushort)Id;

    internal string MaterialId => $"material/block-{Name}";

    internal string TopMaterialId => $"material/block-{Name}-top";

    internal bool IsAir => Id == BlockId.Air;
}
