using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// Flat overview colours for map environments, shared by every map presentation. They are authored sRGB,
/// and mixed and shaded as authored; each is decoded once where it is handed to the Engine
/// (<see cref="ColourSpace.Linear"/>, #9844).
/// </summary>
internal static class MapPalette
{
    /// <summary>Known-place markers: home is green, places reached orange, places only seen a duller tan, dungeon entrances violet, the sled where it was left wood brown, settlements banner red.</summary>
    internal static Color Place(KnownPlaceKind kind) => kind switch
    {
        KnownPlaceKind.Home => new(0.35f, 0.9f, 0.45f, 1),
        KnownPlaceKind.Visited => new(1, 0.38f, 0.1f, 1),
        KnownPlaceKind.Entrance => new(0.62f, 0.32f, 0.95f, 1),
        KnownPlaceKind.Sled => new(0.55f, 0.36f, 0.18f, 1),
        KnownPlaceKind.Boat => new(0.25f, 0.62f, 0.78f, 1),
        KnownPlaceKind.Town => Town,
        _ => new(0.78f, 0.6f, 0.42f, 1),
    };

    /// <summary>Several places drawn as one marker at the current zoom (#9553).</summary>
    internal static readonly Color PlaceCluster = new(0.95f, 0.82f, 0.55f, 1);

    /// <summary>Weather fronts on the map (#9739), by kind id: rain slate blue, snow white, sand ochre, fog grey, the arcane glass storm a prismatic rose.</summary>
    internal static Color Weather(string kind) => kind switch
    {
        "rain" => new(0.36f, 0.46f, 0.62f, 1),
        "snow" => new(0.92f, 0.94f, 1, 1),
        "sand" => new(0.86f, 0.68f, 0.42f, 1),
        "fog" => new(0.78f, 0.8f, 0.8f, 1),
        "glass" => new(0.96f, 0.62f, 0.94f, 1),
        _ => new(0.7f, 0.7f, 0.75f, 1),
    };

    // The environments' colours are steps of the content palette's ramps (content/style/palette.json, #9813),
    // owned by MapColours so offline tools can read them without pulling in Engine types.
    internal static readonly (string Ramp, int Step) StoneSource = MapColours.StoneSource, RiverSource = MapColours.RiverSource;
    internal static readonly Color Stone = ToColor(MapColours.Stone);
    internal static readonly Color River = ToColor(MapColours.River);

    /// <summary>Lakes (#9877): fresh water as deep as a river's, a salt lake pale and milky, a playa a dry salt-crusted tan.</summary>
    internal static readonly Color Lake = ToColor(MapColours.Lake);
    internal static readonly Color SaltLake = ToColor(MapColours.SaltLake);
    internal static readonly Color Playa = ToColor(MapColours.Playa);

    /// <summary>The colour a lake of a kind is drawn in on the map and the horizon.</summary>
    internal static Color LakeColour(LakeKind kind) => ToColor(MapColours.LakeColour(kind));

    /// <summary>A settlement's marker (#9817, #9875): a banner red from the cloth ramp.</summary>
    internal static readonly (string Ramp, int Step) TownSource = MapColours.TownSource;
    internal static readonly Color Town = ToColor(MapColours.Town);

    /// <summary>The frontier's posts on the map (#9817): a darker cloth red, to read on snow.</summary>
    internal static readonly (string Ramp, int Step) FrontierSource = MapColours.FrontierSource;
    internal static readonly Color Frontier = ToColor(MapColours.Frontier);

    /// <summary>Each environment's ramp and step in the content palette.</summary>
    internal static (string Ramp, int Step) Source(MapBiome biome) => MapColours.Source(biome);

    internal static Color For(MapBiome biome) => ToColor(MapColours.For(biome));

    /// <summary>A palette colour as the palette file writes it: sRGB hex.</summary>
    internal static Color Hex(int rgb) => ToColor(MapColours.Hex(rgb));

    /// <summary>A sample's environment colour, greyed toward stone as its rock is exposed.</summary>
    internal static Color Tint(MapSample sample) => ToColor(MapColours.Tint(sample));

    private static Color ToColor(MapRgb colour) => new(colour.R, colour.G, colour.B, 1);
}
