using System.Globalization;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.World;

/// <summary>An authored sRGB colour triple (0..1) independent of Engine renderer types.</summary>
internal readonly record struct MapRgb(float R, float G, float B);

/// <summary>
/// Pure sRGB overview colours for map environments (#9813, #12640), shared by the map view,
/// horizon ground, world export, and offline tools without pulling in Engine types.
/// </summary>
internal static class MapColours
{
    private const float RockBlend = 0.45f;

    // The environments' colours are steps of the content palette's ramps (content/style/palette.json, #9813),
    // so the map, the horizon and the authored materials share one palette: a ramp's name and its step
    // (0 dark to 4 light). WorldMap's checks hold them to the file.
    internal static readonly (string Ramp, int Step) StoneSource = ("stone", 2), RiverSource = ("water", 2);
    internal static readonly MapRgb Stone = Hex(0x6f6a62);
    internal static readonly MapRgb River = Hex(0x3f7378);

    /// <summary>Lakes (#9877): fresh water as deep as a river's, a salt lake pale and milky, a playa a dry salt-crusted tan.</summary>
    internal static readonly MapRgb Lake = Hex(0x335f74);
    internal static readonly MapRgb SaltLake = Hex(0x9fbcc0);
    internal static readonly MapRgb Playa = Hex(0xcdbf9c);

    /// <summary>The colour a lake of a kind is drawn in on the map and the horizon.</summary>
    internal static MapRgb LakeColour(LakeKind kind) => kind switch
    {
        LakeKind.Salt => SaltLake,
        LakeKind.Playa => Playa,
        _ => Lake,
    };

    /// <summary>A settlement's marker (#9817, #9875): a banner red from the cloth ramp.</summary>
    internal static readonly (string Ramp, int Step) TownSource = ("cloth", 2);
    internal static readonly MapRgb Town = Hex(0xa5463a);

    /// <summary>The frontier's posts on the map (#9817): a darker cloth red, to read on snow.</summary>
    internal static readonly (string Ramp, int Step) FrontierSource = ("cloth", 1);
    internal static readonly MapRgb Frontier = Hex(0x7a2f22);

    /// <summary>Each environment's ramp and step in the content palette.</summary>
    internal static (string Ramp, int Step) Source(MapBiome biome) => biome switch
    {
        MapBiome.Sea => ("water", 1),
        MapBiome.IceField => ("snow", 3),
        MapBiome.Tundra => ("sage", 3),
        MapBiome.BorealForest => ("teal", 0),
        MapBiome.ColdSteppe => ("sage", 2),
        MapBiome.TemperateForest => ("foliage", 2),
        MapBiome.Grassland => ("meadow", 2),
        MapBiome.Shrubland => ("sandstone", 2),
        MapBiome.Desert => ("sandstone", 3),
        MapBiome.Rainforest => ("foliage", 1),
        _ => ("stone", 2),
    };

    internal static MapRgb For(MapBiome biome) => biome switch
    {
        MapBiome.Sea => Hex(0x2c5560),
        MapBiome.IceField => Hex(0xe2e2dc),
        MapBiome.Tundra => Hex(0x9ea183),
        MapBiome.BorealForest => Hex(0x2d4a48),
        MapBiome.ColdSteppe => Hex(0x7a8160),
        MapBiome.TemperateForest => Hex(0x476530),
        MapBiome.Grassland => Hex(0x6c8a36),
        MapBiome.Shrubland => Hex(0xc7966c),
        MapBiome.Desert => Hex(0xe0b98a),
        MapBiome.Rainforest => Hex(0x2f4a27),
        _ => Hex(0x6f6a62),
    };

    /// <summary>A palette colour as the palette file writes it: sRGB hex.</summary>
    internal static MapRgb Hex(int rgb) => new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);

    /// <summary>A sample's environment colour, greyed toward stone as its rock is exposed.</summary>
    internal static MapRgb Tint(MapSample sample)
    {
        MapRgb baseColor = For(WorldMap.Biome(sample));
        float r = (float)sample.Rock * RockBlend;
        return new(
            baseColor.R + ((Stone.R - baseColor.R) * r),
            baseColor.G + ((Stone.G - baseColor.G) * r),
            baseColor.B + ((Stone.B - baseColor.B) * r));
    }

    internal static string Css(MapRgb colour) => string.Create(CultureInfo.InvariantCulture,
        $"#{Channel(colour.R):x2}{Channel(colour.G):x2}{Channel(colour.B):x2}");

    private static int Channel(float value) => (int)Math.Round(Math.Clamp(value, 0, 1) * byte.MaxValue);
}
