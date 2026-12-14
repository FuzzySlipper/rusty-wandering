using System.Collections.ObjectModel;
using System.Text.Json;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Audio;

internal enum MusicPlayMode : byte
{
    Playlist,
    Loop,
}

internal enum MusicPickStrategy : byte
{
    Shuffle,
    SiteSeeded,
}

internal enum MusicMood : byte
{
    Sunny,
    Rain,
    Snow,
    Night,
}

internal sealed record MusicDefaults(
    MusicPlayMode Mode,
    double GapSecondsMin,
    double GapSecondsMax,
    MusicPickStrategy Pick,
    double FadeSeconds,
    double EnvironmentalDwellSeconds,
    double DiscreteDwellSeconds,
    float DuckGain,
    float MusicVolume);

internal sealed record MusicThresholds(
    double RainPrecipitation,
    double SnowPrecipitation,
    double SpecialWeatherStrength,
    double PoiRadiusMetres);

internal sealed record MusicTrack(
    string Id,
    string Title,
    string File,
    double DurationSeconds,
    float GainDb,
    bool Loopable,
    string? SourceFile);

internal sealed record MusicBucket(
    string Id,
    string Label,
    string Group,
    string? Fallback,
    bool FallThrough,
    MusicPlayMode? Mode,
    double? GapSecondsMin,
    double? GapSecondsMax,
    MusicPickStrategy? Pick,
    IReadOnlyList<string> Tracks)
{
    internal MusicPlayMode EffectiveMode(MusicDefaults defaults) => Mode ?? defaults.Mode;
    internal double EffectiveGapMin(MusicDefaults defaults) => GapSecondsMin ?? defaults.GapSecondsMin;
    internal double EffectiveGapMax(MusicDefaults defaults) => GapSecondsMax ?? defaults.GapSecondsMax;
    internal MusicPickStrategy EffectivePick(MusicDefaults defaults) => Pick ?? defaults.Pick;
}

/// <summary>
/// Data-driven soundtrack definition (<c>content/game/music/catalog.json</c>): tracks, named context buckets,
/// biome-to-region-family mapping, configurable pacing/gap defaults, and weather/POI thresholds.
/// Pure and Engine-free so both <c>DataCheck</c> and unit lanes run it directly.
/// </summary>
internal sealed class MusicCatalog
{
    internal const string ContentPath = "music/catalog.json";
    internal const string DefaultOverworldBucketId = "region:default/sunny";
    internal const string CanyonRegionFamily = "canyon";
    internal const string DefaultRegionFamily = "default";

    private const int ExpectedVersion = 1;
    private const float MinGainDb = -30f;
    private const float MaxGainDb = 12f;

    internal static readonly IReadOnlyList<string> SupportedExtensions = [".ogg", ".opus", ".mp3", ".flac", ".wav"];
    private static readonly HashSet<string> ValidGroups = ["overworld", "event", "place", "building", "settlement", "underground", "poi", "weather", "custom"];

    internal MusicCatalog(
        int version,
        MusicDefaults defaults,
        MusicThresholds thresholds,
        IReadOnlyDictionary<MapBiome, string> regions,
        IReadOnlyDictionary<string, MusicTrack> tracks,
        IReadOnlyDictionary<string, MusicBucket> buckets)
    {
        Version = version;
        Defaults = defaults;
        Thresholds = thresholds;
        Regions = new ReadOnlyDictionary<MapBiome, string>(new Dictionary<MapBiome, string>(regions));
        Tracks = new ReadOnlyDictionary<string, MusicTrack>(new Dictionary<string, MusicTrack>(tracks, StringComparer.Ordinal));
        Buckets = new ReadOnlyDictionary<string, MusicBucket>(new Dictionary<string, MusicBucket>(buckets, StringComparer.Ordinal));
    }

    internal int Version { get; }
    internal MusicDefaults Defaults { get; }
    internal MusicThresholds Thresholds { get; }
    internal IReadOnlyDictionary<MapBiome, string> Regions { get; }
    internal IReadOnlyDictionary<string, MusicTrack> Tracks { get; }
    internal IReadOnlyDictionary<string, MusicBucket> Buckets { get; }

    internal string RegionFor(MapBiome biome) =>
        Regions.TryGetValue(biome, out string? family) ? family : DefaultRegionFamily;

    internal static MusicCatalog Read(ProductContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Parse(content.ReadText(ContentPath));
    }

    internal static MusicCatalog Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Music catalog root must be a JSON object.");

        int version = RequireInt(root, "version");
        if (version != ExpectedVersion)
            throw new InvalidDataException($"Unsupported music catalog version {version}; expected {ExpectedVersion}.");

        MusicDefaults defaults = ParseDefaults(RequireObject(root, "defaults"));
        MusicThresholds thresholds = ParseThresholds(RequireObject(root, "thresholds"));
        Dictionary<MapBiome, string> regions = ParseRegions(RequireObject(root, "regions"));
        Dictionary<string, MusicTrack> tracks = ParseTracks(RequireObject(root, "tracks"));
        Dictionary<string, MusicBucket> buckets = ParseBuckets(RequireObject(root, "buckets"), tracks);

        ValidateBuckets(buckets, defaults);
        return new MusicCatalog(version, defaults, thresholds, regions, tracks, buckets);
    }

    private static MusicDefaults ParseDefaults(JsonElement element)
    {
        MusicPlayMode mode = ParseMode(RequireString(element, "mode"), "defaults.mode");
        double gapMin = RequireNonNegativeFinite(element, "gapSecondsMin", "defaults");
        double gapMax = RequireNonNegativeFinite(element, "gapSecondsMax", "defaults");
        if (gapMin > gapMax)
            throw new InvalidDataException("defaults.gapSecondsMin must not exceed defaults.gapSecondsMax.");
        MusicPickStrategy pick = ParsePick(RequireString(element, "pick"), "defaults.pick");
        double fade = RequireNonNegativeFinite(element, "fadeSeconds", "defaults");
        double envDwell = RequireNonNegativeFinite(element, "environmentalDwellSeconds", "defaults");
        double discreteDwell = RequireNonNegativeFinite(element, "discreteDwellSeconds", "defaults");
        float duckGain = (float)RequireRange(element, "duckGain", 0, 1, "defaults");
        float musicVolume = (float)RequireRange(element, "musicVolume", 0.001, 1, "defaults");
        return new MusicDefaults(mode, gapMin, gapMax, pick, fade, envDwell, discreteDwell, duckGain, musicVolume);
    }

    private static MusicThresholds ParseThresholds(JsonElement element)
    {
        double rain = RequireRange(element, "rainPrecipitation", 0, 1, "thresholds");
        double snow = RequireRange(element, "snowPrecipitation", 0, 1, "thresholds");
        double weather = RequireRange(element, "specialWeatherStrength", 0, 1, "thresholds");
        double poiRadius = RequireRange(element, "poiRadiusMetres", 1, 2000, "thresholds");
        return new MusicThresholds(rain, snow, weather, poiRadius);
    }

    private static Dictionary<MapBiome, string> ParseRegions(JsonElement element)
    {
        Dictionary<MapBiome, string> map = [];
        foreach (JsonProperty prop in element.EnumerateObject())
        {
            if (!Enum.TryParse(prop.Name, ignoreCase: false, out MapBiome biome) || !Enum.IsDefined(biome))
                throw new InvalidDataException($"Unknown MapBiome '{prop.Name}' in music catalog regions.");
            string family = RequireNonEmptyString(prop.Value, $"regions.{prop.Name}");
            map[biome] = family;
        }
        foreach (MapBiome biome in Enum.GetValues<MapBiome>())
        {
            if (!map.ContainsKey(biome))
                throw new InvalidDataException($"Music catalog regions is missing MapBiome '{biome}'.");
        }
        return map;
    }

    private static Dictionary<string, MusicTrack> ParseTracks(JsonElement element)
    {
        Dictionary<string, MusicTrack> map = new(StringComparer.Ordinal);
        foreach (JsonProperty prop in element.EnumerateObject())
        {
            string id = prop.Name;
            if (string.IsNullOrWhiteSpace(id))
                throw new InvalidDataException("Track ID cannot be blank.");
            if (prop.Value.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"Track '{id}' must be a JSON object.");

            string title = RequireNonEmptyString(prop.Value, "title", $"tracks.{id}");
            string file = RequireTrackFile(prop.Value, $"tracks.{id}");
            double duration = RequirePositiveFinite(prop.Value, "durationSeconds", $"tracks.{id}");
            float gainDb = OptionalFinite(prop.Value, "gainDb", 0f, MinGainDb, MaxGainDb, $"tracks.{id}");
            bool loopable = prop.Value.TryGetProperty("loopable", out JsonElement loopEl) && loopEl.ValueKind == JsonValueKind.True;
            string? sourceFile = prop.Value.TryGetProperty("sourceFile", out JsonElement srcEl) && srcEl.ValueKind == JsonValueKind.String
                ? srcEl.GetString()
                : null;
            map[id] = new MusicTrack(id, title, file, duration, gainDb, loopable, sourceFile);
        }
        return map;
    }

    private static Dictionary<string, MusicBucket> ParseBuckets(JsonElement element, IReadOnlyDictionary<string, MusicTrack> tracks)
    {
        Dictionary<string, MusicBucket> map = new(StringComparer.Ordinal);
        foreach (JsonProperty prop in element.EnumerateObject())
        {
            string id = prop.Name;
            if (string.IsNullOrWhiteSpace(id))
                throw new InvalidDataException("Bucket ID cannot be blank.");
            if (prop.Value.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"Bucket '{id}' must be a JSON object.");

            JsonElement obj = prop.Value;
            string label = RequireNonEmptyString(obj, "label", $"buckets.{id}");
            string group = RequireNonEmptyString(obj, "group", $"buckets.{id}");
            if (!ValidGroups.Contains(group))
                throw new InvalidDataException($"Bucket '{id}' has unsupported group '{group}'.");

            string? fallback = null;
            if (obj.TryGetProperty("fallback", out JsonElement fbEl) && fbEl.ValueKind != JsonValueKind.Null)
            {
                fallback = RequireNonEmptyString(fbEl, $"buckets.{id}.fallback");
            }

            bool fallThrough = obj.TryGetProperty("fallThrough", out JsonElement ftEl) && ftEl.ValueKind == JsonValueKind.True;

            MusicPlayMode? mode = obj.TryGetProperty("mode", out JsonElement modeEl) && modeEl.ValueKind != JsonValueKind.Null
                ? ParseMode(RequireNonEmptyString(modeEl, $"buckets.{id}.mode"), $"buckets.{id}.mode")
                : null;

            double? gapMin = obj.TryGetProperty("gapSecondsMin", out JsonElement gMinEl) && gMinEl.ValueKind != JsonValueKind.Null
                ? RequireNonNegativeFiniteNumber(gMinEl, $"buckets.{id}.gapSecondsMin")
                : null;

            double? gapMax = obj.TryGetProperty("gapSecondsMax", out JsonElement gMaxEl) && gMaxEl.ValueKind != JsonValueKind.Null
                ? RequireNonNegativeFiniteNumber(gMaxEl, $"buckets.{id}.gapSecondsMax")
                : null;

            MusicPickStrategy? pick = obj.TryGetProperty("pick", out JsonElement pickEl) && pickEl.ValueKind != JsonValueKind.Null
                ? ParsePick(RequireNonEmptyString(pickEl, $"buckets.{id}.pick"), $"buckets.{id}.pick")
                : null;

            if (!obj.TryGetProperty("tracks", out JsonElement tracksEl) || tracksEl.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"Bucket '{id}' must declare a 'tracks' array.");

            List<string> trackIds = [];
            foreach (JsonElement item in tracksEl.EnumerateArray())
            {
                string trackId = RequireNonEmptyString(item, $"buckets.{id}.tracks[]");
                if (!tracks.ContainsKey(trackId))
                    throw new InvalidDataException($"Bucket '{id}' references unknown track '{trackId}'.");
                trackIds.Add(trackId);
            }

            map[id] = new MusicBucket(id, label, group, fallback, fallThrough, mode, gapMin, gapMax, pick, trackIds);
        }
        return map;
    }

    private static void ValidateBuckets(IReadOnlyDictionary<string, MusicBucket> buckets, MusicDefaults defaults)
    {
        if (!buckets.ContainsKey(DefaultOverworldBucketId))
            throw new InvalidDataException($"Music catalog must define baseline bucket '{DefaultOverworldBucketId}'.");

        foreach (MusicMood mood in Enum.GetValues<MusicMood>())
        {
            string moodKey = MoodToken(mood);
            string defaultKey = $"region:{DefaultRegionFamily}/{moodKey}";
            if (!buckets.ContainsKey(defaultKey))
                throw new InvalidDataException($"Music catalog must define default mood bucket '{defaultKey}'.");
            string canyonKey = $"region:{CanyonRegionFamily}/{moodKey}";
            if (!buckets.ContainsKey(canyonKey))
                throw new InvalidDataException($"Music catalog must define canyon bucket '{canyonKey}'.");
        }

        foreach (MusicBucket bucket in buckets.Values)
        {
            double gapMin = bucket.EffectiveGapMin(defaults);
            double gapMax = bucket.EffectiveGapMax(defaults);
            if (gapMin > gapMax)
                throw new InvalidDataException($"Bucket '{bucket.Id}' has gapSecondsMin ({gapMin}) > gapSecondsMax ({gapMax}).");

            HashSet<string> visited = new(StringComparer.Ordinal) { bucket.Id };
            string? cursor = bucket.Fallback;
            while (cursor is not null)
            {
                if (!buckets.TryGetValue(cursor, out MusicBucket? next))
                    throw new InvalidDataException($"Bucket '{bucket.Id}' fallback '{cursor}' does not exist.");
                if (!visited.Add(cursor))
                    throw new InvalidDataException($"Music catalog fallback cycle detected involving '{bucket.Id}' and '{cursor}'.");
                cursor = next.Fallback;
            }
        }
    }

    internal static string MoodToken(MusicMood mood) => mood switch
    {
        MusicMood.Sunny => "sunny",
        MusicMood.Rain => "rain",
        MusicMood.Snow => "snow",
        MusicMood.Night => "night",
        _ => "sunny",
    };

    private static string RequireTrackFile(JsonElement obj, string context)
    {
        string file = RequireNonEmptyString(obj, "file", context).Replace('\\', '/');
        if (file.StartsWith('/') || file.Contains("..", StringComparison.Ordinal))
            throw new InvalidDataException($"{context}.file '{file}' must be a relative container path.");
        string ext = Path.GetExtension(file).ToLowerInvariant();
        if (!SupportedExtensions.Contains(ext, StringComparer.Ordinal))
            throw new InvalidDataException($"{context}.file '{file}' has unsupported audio extension '{ext}'.");
        return file;
    }

    private static MusicPlayMode ParseMode(string value, string context) => value switch
    {
        "playlist" => MusicPlayMode.Playlist,
        "loop" => MusicPlayMode.Loop,
        _ => throw new InvalidDataException($"Invalid mode '{value}' at {context}; expected 'playlist' or 'loop'."),
    };

    private static MusicPickStrategy ParsePick(string value, string context) => value switch
    {
        "shuffle" => MusicPickStrategy.Shuffle,
        "site-seeded" => MusicPickStrategy.SiteSeeded,
        _ => throw new InvalidDataException($"Invalid pick strategy '{value}' at {context}; expected 'shuffle' or 'site-seeded'."),
    };

    private static JsonElement RequireObject(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement child) || child.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"Music catalog missing required object '{name}'.");
        return child;
    }

    private static int RequireInt(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement child) || child.ValueKind != JsonValueKind.Number || !child.TryGetInt32(out int value))
            throw new InvalidDataException($"Music catalog missing required integer '{name}'.");
        return value;
    }

    private static string RequireString(JsonElement parent, string name) => RequireNonEmptyString(parent, name, "catalog");

    private static string RequireNonEmptyString(JsonElement parent, string name, string context)
    {
        if (!parent.TryGetProperty(name, out JsonElement child))
            throw new InvalidDataException($"{context} missing required string '{name}'.");
        return RequireNonEmptyString(child, $"{context}.{name}");
    }

    private static string RequireNonEmptyString(JsonElement element, string context)
    {
        if (element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
            throw new InvalidDataException($"{context} must be a non-empty string.");
        return element.GetString()!.Trim();
    }

    private static double RequireNonNegativeFinite(JsonElement parent, string name, string context)
    {
        if (!parent.TryGetProperty(name, out JsonElement child))
            throw new InvalidDataException($"{context} missing required number '{name}'.");
        return RequireNonNegativeFiniteNumber(child, $"{context}.{name}");
    }

    private static double RequireNonNegativeFiniteNumber(JsonElement element, string context)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out double value) || !double.IsFinite(value) || value < 0)
            throw new InvalidDataException($"{context} must be a finite non-negative number.");
        return value;
    }

    private static double RequirePositiveFinite(JsonElement parent, string name, string context)
    {
        double value = RequireNonNegativeFinite(parent, name, context);
        if (value <= 0)
            throw new InvalidDataException($"{context}.{name} must be > 0.");
        return value;
    }

    private static double RequireRange(JsonElement parent, string name, double min, double max, string context)
    {
        if (!parent.TryGetProperty(name, out JsonElement child) || child.ValueKind != JsonValueKind.Number
            || !child.TryGetDouble(out double value) || !double.IsFinite(value) || value < min || value > max)
        {
            throw new InvalidDataException($"{context}.{name} must be between {min} and {max}.");
        }
        return value;
    }

    private static float OptionalFinite(JsonElement parent, string name, float fallback, float min, float max, string context)
    {
        if (!parent.TryGetProperty(name, out JsonElement child) || child.ValueKind == JsonValueKind.Null)
            return fallback;
        if (child.ValueKind != JsonValueKind.Number || !child.TryGetDouble(out double value) || !double.IsFinite(value) || value < min || value > max)
            throw new InvalidDataException($"{context}.{name} must be between {min} and {max}.");
        return (float)value;
    }
}
