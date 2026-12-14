using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Audio;

/// <summary>
/// Snapshot of where the player stands for contextual music selection. Built by the product from
/// world, weather, town, and dungeon state so resolution stays pure and testable.
/// </summary>
internal readonly record struct MusicPlace(
    bool OnTitle = false,
    string? EventId = null,
    string? NamedPlaceId = null,
    string? BuildingService = null,
    string? UndergroundKind = null,
    string? PoiKindId = null,
    string? SettlementKindId = null,
    string? SpecialWeatherId = null,
    MapBiome Biome = MapBiome.Grassland,
    bool InCanyon = false,
    bool IsNight = false,
    bool Raining = false,
    bool Snowing = false,
    double Precipitation = 0,
    long SiteSeed = 0);

internal readonly record struct MusicResolution(
    string DesiredBucketId,
    string? EffectiveBucketId,
    bool IsDiscreteChange,
    IReadOnlyList<string> CandidatesTried);

/// <summary>
/// Resolves a <see cref="MusicPlace"/> against <see cref="MusicCatalog"/> using the 6-tier override
/// priority ladder and explicit per-bucket fallback / hard-boundary rules.
/// </summary>
internal static class MusicResolver
{
    internal static MusicResolution Resolve(
        MusicCatalog catalog,
        MusicPlace place,
        Func<string, bool>? hasPlayableTrack = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        hasPlayableTrack ??= bucketId => catalog.Buckets.TryGetValue(bucketId, out MusicBucket? b) && b.Tracks.Count > 0;

        List<string> candidates = BuildCandidates(catalog, place);
        string desired = candidates.Count > 0 ? candidates[0] : MusicCatalog.DefaultOverworldBucketId;
        bool discrete = IsDiscreteTier(place);

        List<string> tried = [];
        HashSet<string> seen = new(StringComparer.Ordinal);

        foreach (string candidate in candidates)
        {
            if (!catalog.Buckets.TryGetValue(candidate, out MusicBucket? start))
                continue;

            bool blocked = false;
            HashSet<string> chainVisited = new(StringComparer.Ordinal);
            MusicBucket? cursor = start;
            while (cursor is not null && chainVisited.Add(cursor.Id))
            {
                if (seen.Add(cursor.Id))
                    tried.Add(cursor.Id);

                if (hasPlayableTrack(cursor.Id))
                    return new MusicResolution(desired, cursor.Id, discrete, tried);

                if (!cursor.FallThrough && cursor.Fallback is null)
                {
                    blocked = true;
                    break;
                }

                cursor = cursor.Fallback is not null && catalog.Buckets.TryGetValue(cursor.Fallback, out MusicBucket? fb)
                    ? fb
                    : null;
            }

            if (blocked)
                return new MusicResolution(desired, null, discrete, tried);
        }

        return new MusicResolution(desired, null, discrete, tried);
    }

    internal static MusicMood ResolveMood(MusicCatalog catalog, MusicPlace place)
    {
        if (place.IsNight) return MusicMood.Night;
        if (place.Snowing && place.Precipitation >= catalog.Thresholds.SnowPrecipitation)
            return MusicMood.Snow;
        if (place.Raining && place.Precipitation >= catalog.Thresholds.RainPrecipitation)
            return MusicMood.Rain;
        return MusicMood.Sunny;
    }

    private static bool IsDiscreteTier(MusicPlace place) =>
        place.OnTitle
        || !string.IsNullOrWhiteSpace(place.EventId)
        || !string.IsNullOrWhiteSpace(place.NamedPlaceId)
        || !string.IsNullOrWhiteSpace(place.BuildingService)
        || !string.IsNullOrWhiteSpace(place.UndergroundKind)
        || !string.IsNullOrWhiteSpace(place.SettlementKindId)
        || !string.IsNullOrWhiteSpace(place.PoiKindId);

    private static List<string> BuildCandidates(MusicCatalog catalog, MusicPlace place)
    {
        List<string> list = [];

        void AddWithOptionalNight(string baseId)
        {
            if (place.IsNight)
            {
                string nightId = $"{baseId}/night";
                if (catalog.Buckets.ContainsKey(nightId))
                    list.Add(nightId);
            }
            if (catalog.Buckets.ContainsKey(baseId))
                list.Add(baseId);
        }

        // 1. Transient / Title / Event
        if (place.OnTitle)
        {
            list.Add("event:title");
            return list;
        }
        if (!string.IsNullOrWhiteSpace(place.EventId))
        {
            AddWithOptionalNight($"event:{place.EventId}");
        }

        // 2. Named hero place / building
        if (!string.IsNullOrWhiteSpace(place.NamedPlaceId))
        {
            AddWithOptionalNight($"place:{place.NamedPlaceId}");
        }

        // 3. Building / service interior
        if (!string.IsNullOrWhiteSpace(place.BuildingService))
        {
            AddWithOptionalNight($"building:{place.BuildingService}");
            if (catalog.Buckets.ContainsKey("building:default"))
                list.Add("building:default");
        }

        // 4. Special location / underground / settlement
        if (!string.IsNullOrWhiteSpace(place.UndergroundKind))
        {
            AddWithOptionalNight($"underground:{place.UndergroundKind}");
            if (catalog.Buckets.ContainsKey("underground:default"))
                list.Add("underground:default");
            return list;
        }

        if (!string.IsNullOrWhiteSpace(place.SettlementKindId))
        {
            AddWithOptionalNight($"settlement:{place.SettlementKindId}");
            if (catalog.Buckets.ContainsKey("settlement:default"))
                list.Add("settlement:default");
        }
        else if (!string.IsNullOrWhiteSpace(place.PoiKindId))
        {
            AddWithOptionalNight($"poi:{place.PoiKindId}");
        }

        // 5. Special weather (outdoors daytime only; night overrides weather)
        if (!place.IsNight && !string.IsNullOrWhiteSpace(place.SpecialWeatherId))
        {
            string weatherId = $"weather:{place.SpecialWeatherId}";
            if (catalog.Buckets.ContainsKey(weatherId))
                list.Add(weatherId);
        }

        // 6. Baseline overworld (region x mood; fallback chain covers region:default/<mood> -> region:default/sunny,
        // and we also include region:<family>/sunny before region:default/sunny so a region keeps its identity
        // if its mood bucket is empty and default/<mood> is empty too).
        MusicMood mood = ResolveMood(catalog, place);
        string moodToken = MusicCatalog.MoodToken(mood);
        string family = place.InCanyon ? MusicCatalog.CanyonRegionFamily : catalog.RegionFor(place.Biome);

        string primary = $"region:{family}/{moodToken}";
        if (catalog.Buckets.ContainsKey(primary))
            list.Add(primary);
        if (mood != MusicMood.Sunny)
        {
            string regionalSunny = $"region:{family}/sunny";
            if (catalog.Buckets.ContainsKey(regionalSunny))
                list.Add(regionalSunny);
        }

        string defaultMood = $"region:{MusicCatalog.DefaultRegionFamily}/{moodToken}";
        if (catalog.Buckets.ContainsKey(defaultMood) && !list.Contains(defaultMood))
            list.Add(defaultMood);

        if (!list.Contains(MusicCatalog.DefaultOverworldBucketId))
            list.Add(MusicCatalog.DefaultOverworldBucketId);

        return list;
    }
}
