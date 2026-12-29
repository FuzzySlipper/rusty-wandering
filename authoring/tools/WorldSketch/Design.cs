using System.Text.Json;

namespace WorldSketch;

// A world design (#11494), in the vocabulary of the product's continent designs (ContinentDesign.cs,
// Designs/frontier-peninsula.json) but on the globe: every point is [latitude, longitude] in degrees, north and east
// positive, and every width or radius is in kilometres. Crest and summit heights are metres.

/// <summary>A whole world to sketch.</summary>
internal sealed record WorldDesign
{
    public string Name { get; init; } = "world";

    /// <summary>
    /// The names file (#11520), relative to the repository root: what the maps and stats call each feature (<see cref="GlobeNames"/>).
    /// None keeps every feature's design name.
    /// </summary>
    public string? Names { get; init; }

    /// <summary>Seeds the coast and relief noise and the random continents (the command line's --seed overrides it).</summary>
    public int Seed { get; init; } = 1;

    public double RadiusKm { get; init; } = 6371;

    /// <summary>Grid columns; rows are half as many. 1024 gives about 40 km cells on an Earth-size globe.</summary>
    public int Width { get; init; } = 1024;

    /// <summary>How far coast noise may move a coast from its outline (an outline may set its own).</summary>
    public double CoastBandKm { get; init; } = 220;

    public double CoastWavelengthKm { get; init; } = 1300;

    /// <summary>
    /// How far the world may stray from its design, 0 to 2. Up to 1 the land, belts and areas are bent along a smooth
    /// warp (up to about 300 km at 1), coasts grow rougher, belts vary in crest and width along their length, the
    /// detailed globe fits the design over a wider span, and biome edges ragged. Past 1 the world is smudged: coasts and
    /// heights come from one field (ranges on land push headlands out, a broad upland field raises and floods the land, a
    /// rough fractal frays the coast), belts widen, wander and break into massifs with foothills, peaks' and areas'
    /// footprints go ragged, shelves end in a break, rivers cut through rims rather than filling every hollow, and the
    /// detailed globe is held more loosely still. Peaks, sites and the peninsula stay where they are placed; the land
    /// about them bends less. 0 draws the design as given.
    /// </summary>
    public double Freedom { get; init; }

    /// <summary>The highest the lowland's own rolling relief reaches, metres, away from belts and peaks.</summary>
    public double LowlandPeak { get; init; } = 650;

    /// <summary>How far inland the lowland keeps rising from the shore, so a continent's interior drains to its coasts.</summary>
    public double ShoreRampKm { get; init; } = 1500;

    /// <summary>The continental shelf's width, beyond which the sea floor falls to <see cref="AbyssMetres"/>.</summary>
    public double ShelfKm { get; init; } = 160;

    public double AbyssMetres { get; init; } = 4500;

    public DesignClimate Climate { get; init; } = new();

    public IReadOnlyList<DesignLand> Land { get; init; } = [];

    /// <summary>Forced land or sea, applied after the outlines in order.</summary>
    public IReadOnlyList<DesignZone> Fixed { get; init; } = [];

    public IReadOnlyList<DesignBelt> Belts { get; init; } = [];

    public IReadOnlyList<DesignPeak> Peaks { get; init; } = [];

    public IReadOnlyList<DesignArea> Areas { get; init; } = [];

    public DesignRandom? Random { get; init; }

    public DesignPeninsula? Peninsula { get; init; }

    public DesignChaos Chaos { get; init; } = new();

    public IReadOnlyList<DesignBand> Blackouts { get; init; } = [];

    public IReadOnlyList<DesignSite> Sites { get; init; } = [];

    public IReadOnlyList<DesignCrossing> Crossings { get; init; } = [];

    internal static readonly JsonSerializerOptions Json = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    internal static WorldDesign Load(string path)
    {
        string text = File.ReadAllText(path);
        using (JsonDocument doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"{path} is not a JSON object.");
            bool hasLabels = doc.RootElement.TryGetProperty("labels", out _);
            bool hasWorld = doc.RootElement.TryGetProperty("Land", out _)
                || doc.RootElement.TryGetProperty("land", out _)
                || doc.RootElement.TryGetProperty("Random", out _)
                || doc.RootElement.TryGetProperty("random", out _);
            if (hasLabels && !hasWorld)
                throw new InvalidDataException($"{path} is a globe names file, not a world design; select the design itself (it reads Names automatically) or pass this file with --names.");
        }

        return JsonSerializer.Deserialize<WorldDesign>(text, Json)
            ?? throw new InvalidDataException($"{path} holds no world design.");
    }
}

/// <summary>A landmass outline. <see cref="Chaos"/> makes its interior a source of the bad country's chaos (0 to 1).</summary>
internal sealed record DesignLand
{
    public string Name { get; init; } = "";

    public double Chaos { get; init; }

    public double? CoastBandKm { get; init; }

    /// <summary>Whether its name is drawn on the map (default yes).</summary>
    public bool Label { get; init; } = true;

    public IReadOnlyList<double[]> Points { get; init; } = [];
}

internal sealed record DesignZone
{
    public string Name { get; init; } = "";

    public bool Land { get; init; }

    public IReadOnlyList<double[]> Points { get; init; } = [];
}

/// <summary>A range belt: [latitude, longitude, crest metres] points, blended where belts meet.</summary>
internal sealed record DesignBelt
{
    public string Name { get; init; } = "";

    public double HalfWidthKm { get; init; } = 220;

    public double Sharpness { get; init; } = 1.2;

    /// <summary>0 an even ridge, 1 broken peaks well below the crest asked.</summary>
    public double Ruggedness { get; init; } = 0.5;

    public IReadOnlyList<double[]> Points { get; init; } = [];
}

/// <summary>A summit. <c>"Kind": "AncientTower"</c> marks a peak over a buried ancient tower.</summary>
internal sealed record DesignPeak
{
    public string Name { get; init; } = "";

    public string Kind { get; init; } = "Range";

    public double[] At { get; init; } = [0, 0];

    public double Height { get; init; }

    public double RadiusKm { get; init; } = 120;

    /// <summary>1 a smooth hill, more a cone rising from broad skirts.</summary>
    public double Flank { get; init; } = 1;
}

/// <summary>
/// An area of tendencies: <see cref="Lift"/> raises (or lowers) the lowland by that share of <c>LowlandPeak</c>,
/// <see cref="Height"/> makes a plateau, and <see cref="Dryness"/> scales its rain (-1 wetter to 1 drier).
/// </summary>
internal sealed record DesignArea
{
    public string Name { get; init; } = "";

    public double[] At { get; init; } = [0, 0];

    public double RadiusKm { get; init; } = 500;

    public double Lift { get; init; }

    public double? Height { get; init; }

    public double Dryness { get; init; }
}

/// <summary>Seeded continents away from the designed land, for trying baselines.</summary>
internal sealed record DesignRandom
{
    public int? Seed { get; init; }

    public int Count { get; init; } = 2;

    public double MinRadiusKm { get; init; } = 900;

    public double MaxRadiusKm { get; init; } = 2200;

    /// <summary>The least open sea kept between a seeded continent and the designed land.</summary>
    public double ClearKm { get; init; } = 900;

    public double MaxLatitude { get; init; } = 68;

    public bool Ranges { get; init; } = true;
}

/// <summary>Where Wandering's peninsula sits: its product design, placed as a box on the globe.</summary>
internal sealed record DesignPeninsula
{
    /// <summary>The product's continent design, relative to the repository root.</summary>
    public string Design { get; init; } = "src/CraftSurvive.Game/Modules/WorldGen/Land/Designed/Designs/frontier-peninsula.json";

    /// <summary>The box's centre, [latitude, longitude].</summary>
    public double[] At { get; init; } = [44, 0];

    /// <summary>The box's side: the design's -1 to 1 spans this many kilometres.</summary>
    public double SizeKm { get; init; } = 551;

    /// <summary>The bearing of the design's north, degrees clockwise from true north.</summary>
    public double Bearing { get; init; }

    /// <summary>The chaos the design's forbidden mainland beyond the Wall carries as a source.</summary>
    public double MainlandChaos { get; init; } = 1;
}

/// <summary>
/// The bad country's chaos: strong inland on chaos land, spreading over land and dying fast over open water. Its
/// sources grow over <see cref="InlandKm"/> from the coast; it spreads about <see cref="LandReachKm"/> over land and
/// only <see cref="SeaReachKm"/> over the sea.
/// </summary>
internal sealed record DesignChaos
{
    public double InlandKm { get; init; } = 700;

    public double LandReachKm { get; init; } = 900;

    public double SeaReachKm { get; init; } = 60;

    public double LakeReachKm { get; init; } = 250;

    /// <summary>Places that hold chaos back more than their ground would (the Wall, if it does).</summary>
    public IReadOnlyList<DesignWard> Wards { get; init; } = [];
}

/// <summary>A ward along a line, in [latitude, longitude] <see cref="Points"/> or the peninsula design's [x, z].</summary>
internal sealed record DesignWard
{
    public string Name { get; init; } = "";

    public IReadOnlyList<double[]> Points { get; init; } = [];

    public IReadOnlyList<double[]> DesignPoints { get; init; } = [];

    public double HalfWidthKm { get; init; } = 40;

    /// <summary>0 holds nothing back; 1 drains chaos as strongly as the open sea does.</summary>
    public double Strength { get; init; } = 1;
}

/// <summary>A band where blackouts fall, along a line of [latitude, longitude] points, over open water.</summary>
internal sealed record DesignBand
{
    public string Name { get; init; } = "";

    public IReadOnlyList<double[]> Points { get; init; } = [];

    public double HalfWidthKm { get; init; } = 600;

    public double Strength { get; init; } = 1;

    /// <summary>How far out from any coast the band grows to full strength; 0 for a band that lies on its islands.</summary>
    public double CoastFadeKm { get; init; } = 350;
}

/// <summary>A named place, at [latitude, longitude] or at the peninsula design's [x, z].</summary>
internal sealed record DesignSite
{
    public string Name { get; init; } = "";

    public string Kind { get; init; } = "Place";

    public double[]? At { get; init; }

    public double[]? Design { get; init; }
}

/// <summary>A sea crossing between two sites, by name, calling at any others on the way.</summary>
internal sealed record DesignCrossing
{
    public string Name { get; init; } = "";

    public string From { get; init; } = "";

    public string To { get; init; } = "";

    /// <summary>Sites the crossing calls at in order: a harbour on the way, or a cape it coasts round.</summary>
    public IReadOnlyList<string> Via { get; init; } = [];

    /// <summary>A laden sailing ship of the period's day's run in a fair wind.</summary>
    public double KmPerDay { get; init; } = 160;
}

/// <summary>
/// The latitude-band climate. <see cref="Bands"/> are the edges of the trade-wind and westerly belts (30° and 60° on
/// Earth); the dry subtropics sit at the first, the polar front at the second.
/// </summary>
internal sealed record DesignClimate
{
    public double EquatorC { get; init; } = 27;

    public double PoleC { get; init; } = -22;

    public double[] Bands { get; init; } = [30, 60];

    /// <summary>The share of rain the land gives back to the air: how far rain carries inland.</summary>
    public double Recycle { get; init; } = 0.85;

    /// <summary>The world's mean rain, mm a year, which sets the scale of every rain figure.</summary>
    public double GlobalRainMm { get; init; } = 1000;

    /// <summary>How far inland the sea's mildness carries before the interior's own extremes take over.</summary>
    public double ContinentalKm { get; init; } = 900;

    /// <summary>0 turns the warm and cold ocean currents off; 1 is their full shading.</summary>
    public double Currents { get; init; } = 1;
}

// The subset of the product's continent design (ContinentDesign.cs) the sketch reads to place the peninsula:
// positions run -1 to 1 across the map, x east and z south.

internal sealed record PeninsulaDesign
{
    public string Name { get; init; } = "";

    public double CoastBand { get; init; } = 0.08;

    public IReadOnlyList<PeninsulaLand> Land { get; init; } = [];

    public IReadOnlyList<PeninsulaZone> Fixed { get; init; } = [];

    public IReadOnlyList<double[]> Neck { get; init; } = [];

    public IReadOnlyList<double[]> Frontier { get; init; } = [];

    public IReadOnlyList<PeninsulaBelt> Belts { get; init; } = [];

    public IReadOnlyList<PeninsulaPeak> Peaks { get; init; } = [];

    public IReadOnlyList<PeninsulaArea> Areas { get; init; } = [];

    public PeninsulaClimate? Climate { get; init; }

    internal static PeninsulaDesign Load(string path) =>
        JsonSerializer.Deserialize<PeninsulaDesign>(File.ReadAllText(path), WorldDesign.Json)
        ?? throw new InvalidDataException($"{path} holds no continent design.");
}

internal sealed record PeninsulaLand
{
    public string Name { get; init; } = "";

    public bool Forbidden { get; init; }

    public IReadOnlyList<double[]> Points { get; init; } = [];
}

internal sealed record PeninsulaZone
{
    public string Name { get; init; } = "";

    public bool Land { get; init; }

    public IReadOnlyList<double[]> Points { get; init; } = [];
}

internal sealed record PeninsulaBelt
{
    public string Name { get; init; } = "";

    public double HalfWidth { get; init; } = 0.05;

    public double Sharpness { get; init; } = 1.5;

    public double Ruggedness { get; init; } = 0.5;

    public IReadOnlyList<double[]> Points { get; init; } = [];
}

internal sealed record PeninsulaPeak
{
    public string Name { get; init; } = "";

    public string Kind { get; init; } = "Range";

    public double[] At { get; init; } = [0, 0];

    public double Height { get; init; }

    public double Radius { get; init; } = 0.04;

    public double Flank { get; init; } = 1;
}

internal sealed record PeninsulaArea
{
    public string Name { get; init; } = "";

    public double[] At { get; init; } = [0, 0];

    public double Radius { get; init; } = 0.1;

    public double Lift { get; init; }

    public double? Height { get; init; }

    public double Dryness { get; init; }
}

internal sealed record PeninsulaClimate
{
    public double ColdToward { get; init; }

    public double WindToward { get; init; } = 90;
}
