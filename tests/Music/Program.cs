using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Audio;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;

Check.Section("shipped catalog parses and covers all region families including canyon", () =>
{
    string catalogPath = Path.Combine(AppContext.BaseDirectory, "Content", "music", "catalog.json");
    MusicCatalog catalog = MusicCatalog.Parse(File.ReadAllText(catalogPath));

    string[] expectedFamilies = ["default", "temperate", "boreal", "alpine", "arid", "rainforest", "coast", "canyon"];
    foreach (string family in expectedFamilies)
    {
        foreach (MusicMood mood in Enum.GetValues<MusicMood>())
        {
            string id = $"region:{family}/{MusicCatalog.MoodToken(mood)}";
            Check.That(catalog.Buckets.ContainsKey(id), $"catalog defines '{id}'");
        }
    }

    foreach (MapBiome biome in Enum.GetValues<MapBiome>())
        Check.That(catalog.Regions.ContainsKey(biome), $"catalog maps biome '{biome}'");
});

Check.Section("catalog rejects invalid refs, cycles, unknown biomes, bad bounds", () =>
{
    string baseJson = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Content", "music", "catalog.json"));

    JsonObject Clone() => JsonNode.Parse(baseJson)!.AsObject();

    // Missing track reference
    JsonObject missingTrack = Clone();
    missingTrack["buckets"]!["region:default/sunny"]!["tracks"] = new JsonArray("ghost-track");
    Check.Throws<InvalidDataException>(() => MusicCatalog.Parse(missingTrack.ToJsonString()), "rejects unknown track id");

    // Fallback cycle
    JsonObject cycle = Clone();
    cycle["buckets"]!["region:temperate/sunny"]!["fallback"] = "region:boreal/sunny";
    cycle["buckets"]!["region:boreal/sunny"]!["fallback"] = "region:temperate/sunny";
    Check.Throws<InvalidDataException>(() => MusicCatalog.Parse(cycle.ToJsonString()), "rejects fallback cycle");

    // Unknown biome
    JsonObject badBiome = Clone();
    badBiome["regions"]!.AsObject()["LavaLand"] = "arid";
    Check.Throws<InvalidDataException>(() => MusicCatalog.Parse(badBiome.ToJsonString()), "rejects unknown biome");

    // Invalid gap bounds
    JsonObject badGap = Clone();
    badGap["defaults"]!["gapSecondsMin"] = 30;
    badGap["defaults"]!["gapSecondsMax"] = 10;
    Check.Throws<InvalidDataException>(() => MusicCatalog.Parse(badGap.ToJsonString()), "rejects gapSecondsMin > gapSecondsMax");

    // Out-of-range gainDb
    JsonObject badGain = Clone();
    badGain["tracks"]!["t1"] = new JsonObject
    {
        ["title"] = "T1",
        ["file"] = "t1.ogg",
        ["durationSeconds"] = 60,
        ["gainDb"] = 24,
        ["loopable"] = false,
    };
    Check.Throws<InvalidDataException>(() => MusicCatalog.Parse(badGain.ToJsonString()), "rejects out-of-range gainDb");
});

Check.Section("resolver obeys 6-tier priority, canyon family, night over rain, and underground isolation", () =>
{
    MusicCatalog catalog = BuildPopulatedCatalog(
        ("t-sunny", "t-sunny.ogg", 60, 0f, false),
        ("t-night", "t-night.ogg", 60, 0f, false),
        ("t-snow", "t-snow.ogg", 60, 0f, false),
        ("t-canyon", "t-canyon.ogg", 60, 0f, false),
        ("t-ruin-canyon", "t-ruin-canyon.ogg", 60, 0f, false),
        ("t-port", "t-port.ogg", 60, 0f, false),
        ("t-port-night", "t-port-night.ogg", 60, 0f, false),
        ("t-settle", "t-settle.ogg", 60, 0f, false),
        ("t-inn", "t-inn.ogg", 60, 0f, false),
        ("t-sump", "t-sump.ogg", 60, 0f, false),
        ("t-cave-night", "t-cave-night.ogg", 60, 0f, false),
        ("t-title", "t-title.ogg", 60, 0f, false),
        ("t-glass", "t-glass.ogg", 60, 0f, false));

    // Title overrides everything
    Check.Equal("event:title", MusicResolver.Resolve(catalog, new MusicPlace(OnTitle: true, SettlementKindId: "port")).EffectiveBucketId, "title wins");

    // Night beats rain/snow outdoors (no night+rain split)
    Check.Equal("region:default/night",
        MusicResolver.Resolve(catalog, new MusicPlace(Biome: MapBiome.TemperateForest, IsNight: true, Raining: true, Precipitation: 0.9)).EffectiveBucketId,
        "night overrides rain");

    // Snow vs sunny by day
    Check.Equal("region:default/snow",
        MusicResolver.Resolve(catalog, new MusicPlace(Biome: MapBiome.Alpine, Snowing: true, Precipitation: 0.8)).EffectiveBucketId,
        "snow plays over alpine snowstorm");

    // Canyon overrides underlying biome
    Check.Equal("region:canyon/sunny",
        MusicResolver.Resolve(catalog, new MusicPlace(Biome: MapBiome.TemperateForest, InCanyon: true)).EffectiveBucketId,
        "canyon overrides biome");

    // Ruin canyon POI beats canyon baseline when populated
    Check.Equal("poi:ruin-canyon",
        MusicResolver.Resolve(catalog, new MusicPlace(Biome: MapBiome.Desert, InCanyon: true, PoiKindId: "ruin-canyon")).EffectiveBucketId,
        "poi:ruin-canyon wins over canyon baseline");

    // Unpopulated POI falls back into canyon/sunny
    Check.Equal("region:canyon/sunny",
        MusicResolver.Resolve(catalog, new MusicPlace(Biome: MapBiome.Desert, InCanyon: true, PoiKindId: "ruin")).EffectiveBucketId,
        "empty poi falls back to canyon baseline");

    // Special weather glass storm beats overworld daytime
    Check.Equal("weather:glass",
        MusicResolver.Resolve(catalog, new MusicPlace(Biome: MapBiome.Grassland, SpecialWeatherId: "glass", Precipitation: 0.6)).EffectiveBucketId,
        "glass storm overrides daytime overworld");

    // Building beats settlement; empty building falls back to settlement; optional /night sibling works
    Check.Equal("building:inn",
        MusicResolver.Resolve(catalog, new MusicPlace(BuildingService: "inn", SettlementKindId: "port")).EffectiveBucketId,
        "inn overrides port");
    Check.Equal("settlement:port",
        MusicResolver.Resolve(catalog, new MusicPlace(BuildingService: "butcher", SettlementKindId: "port")).EffectiveBucketId,
        "empty butcher falls back to port");
    Check.Equal("settlement:port/night",
        MusicResolver.Resolve(catalog, new MusicPlace(SettlementKindId: "port", IsNight: true)).EffectiveBucketId,
        "optional /night sibling wins at night");

    // Empty Port Lee override falls through to contextual inn and night settlement cues (R11719-6)
    Check.Equal("building:inn",
        MusicResolver.Resolve(catalog, new MusicPlace(NamedPlaceId: "port-lee", BuildingService: "inn", SettlementKindId: "port")).EffectiveBucketId,
        "empty place:port-lee falls through to inn");
    Check.Equal("settlement:port/night",
        MusicResolver.Resolve(catalog, new MusicPlace(NamedPlaceId: "port-lee", SettlementKindId: "port", IsNight: true)).EffectiveBucketId,
        "empty place:port-lee falls through to settlement:port/night outdoors at night");
    Check.Equal("settlement:port/night",
        MusicResolver.Resolve(catalog, new MusicPlace(NamedPlaceId: "port-lee", BuildingService: "butcher", SettlementKindId: "port", IsNight: true)).EffectiveBucketId,
        "empty building:butcher at Port Lee falls through building:default to settlement:port/night");
    Check.Equal("settlement:port",
        MusicResolver.Resolve(catalog, new MusicPlace(NamedPlaceId: "port-lee", BuildingService: "butcher", SettlementKindId: "port")).EffectiveBucketId,
        "empty building:butcher at Port Lee falls through building:default to settlement:port");

    // Empty poi:ruin-canyon at night in canyon falls through to region:default/night (never region:canyon/sunny)
    Check.Equal("region:default/night",
        MusicResolver.Resolve(
            catalog,
            new MusicPlace(Biome: MapBiome.Desert, InCanyon: true, PoiKindId: "ruin-canyon", IsNight: true),
            id => id != "poi:ruin-canyon" && catalog.Buckets.TryGetValue(id, out MusicBucket? b) && b.Tracks.Count > 0).EffectiveBucketId,
        "empty poi:ruin-canyon at night falls through to night overworld");

    // Underground hard boundary: empty cave isolates to silence rather than sunny overworld;
    // optional underground:<kind>/night sibling selects at night without leaking (R11719-4).
    Check.Equal((string?)null,
        MusicResolver.Resolve(catalog, new MusicPlace(UndergroundKind: "cave", Biome: MapBiome.TemperateForest)).EffectiveBucketId,
        "empty cave isolates to silence");
    Check.Equal((string?)null,
        MusicResolver.Resolve(
            catalog,
            new MusicPlace(UndergroundKind: "cave", Biome: MapBiome.TemperateForest, IsNight: true),
            id => id != "underground:cave/night" && catalog.Buckets.TryGetValue(id, out MusicBucket? b) && b.Tracks.Count > 0).EffectiveBucketId,
        "empty cave at night isolates to silence without leaking");
    Check.Equal("underground:cave/night",
        MusicResolver.Resolve(catalog, new MusicPlace(UndergroundKind: "cave", Biome: MapBiome.TemperateForest, IsNight: true)).EffectiveBucketId,
        "underground:cave/night selects when IsNight=true");
    Check.Equal("underground:foul-sump",
        MusicResolver.Resolve(catalog, new MusicPlace(UndergroundKind: "foul-sump", Biome: MapBiome.TemperateForest)).EffectiveBucketId,
        "foul-sump plays underground track");
});

Check.Section("director handles dwell hysteresis, two-voice crossfade, clip/voice disposal, gaps, and ducking", () =>
{
    MusicCatalog catalog = BuildPopulatedCatalog(
        ("t-sunny-1", "t-sunny-1.ogg", 10, 0f, false),
        ("t-sunny-2", "t-sunny-2.ogg", 10, 0f, false),
        ("t-trimmed", "t-trimmed.ogg", 5, -6f, false),
        ("t-cue-loop", "t-cue-loop.ogg", 4, 0f, true),
        ("t-canyon", "t-canyon.ogg", 12, 0f, false),
        ("t-inn", "t-inn.ogg", 12, 0f, false));

    FakeTrackSource source = new(["t-sunny-1.ogg", "t-sunny-2.ogg", "t-trimmed.ogg", "t-cue-loop.ogg", "t-canyon.ogg", "t-inn.ogg"]);
    FakeVoiceSink sink = new();
    // Deterministic 0.0 -> gap = gapMin (12s), shuffle picks deterministically
    using MusicDirector director = new(catalog, source, sink, () => 0.0);

    // First spawn starts immediately with no dwell
    MusicPlace sunny = new(Biome: MapBiome.Grassland);
    director.Update(0.05, sunny, ducked: false);
    Check.Equal("region:default/sunny", director.CurrentBucketId, "starts immediately on first update");
    Check.Equal(1u, sink.ActiveVoices, "one active voice");
    Check.Equal(1, director.RetainedClipCount, "one retained clip");

    // Finish fade-in (2.5s)
    for (int i = 0; i < 30; i++) director.Update(0.1, sunny, ducked: false);
    Check.That(Math.Abs(sink.LatestVolume - catalog.Defaults.MusicVolume) < 0.01f, $"gainDb=0 stays untouched at musicVolume ({sink.LatestVolume:F3})");

    // Brief biome/canyon spike shorter than environmentalDwellSeconds (4.5s) does NOT switch
    MusicPlace canyon = new(Biome: MapBiome.Grassland, InCanyon: true);
    for (int i = 0; i < 20; i++) director.Update(0.1, canyon, ducked: false); // 2.0s < 4.5s
    Check.Equal("region:default/sunny", director.CurrentBucketId, "ignores brief border crossing");
    director.Update(0.1, sunny, ducked: false); // reset

    // Sustained canyon stay (>= 4.5s) triggers two-voice crossfade
    for (int i = 0; i < 46; i++) director.Update(0.1, canyon, ducked: false);
    Check.Equal("region:canyon/sunny", director.CurrentBucketId, "switches after environmental dwell");
    Check.Equal(2u, sink.ActiveVoices, "crossfade holds two voices mid-transition");

    // Advance past fadeSeconds (2.5s) -> outgoing voice + clip disposed!
    for (int i = 0; i < 26; i++) director.Update(0.1, canyon, ducked: false);
    Check.Equal(1u, sink.ActiveVoices, "outgoing voice disposed after crossfade");
    Check.Equal(1, director.RetainedClipCount, "outgoing clip disposed after crossfade");

    // Natural track completion enters configurable quiet gap (12s min) then starts next track
    for (int i = 0; i < 100; i++) director.Update(0.1, canyon, ducked: false); // past 12s duration
    Check.That(director.InGap, "enters quiet gap after track finishes");
    for (int i = 0; i < 26; i++) director.Update(0.1, canyon, ducked: false); // fade out old
    Check.Equal(0u, sink.ActiveVoices, "silent during quiet gap");

    for (int i = 0; i < 100; i++) director.Update(0.1, canyon, ducked: false); // finish 12s gap (2.6s already elapsed during fade)
    Check.That(!director.InGap && director.CurrentTrackId == "t-canyon", "resumes after quiet gap");

    // Discrete building change switches fast (0.6s) and conversation ducking attenuates
    MusicPlace inn = new(BuildingService: "inn", SettlementKindId: "port");
    for (int i = 0; i < 7; i++) director.Update(0.1, inn, ducked: true);
    Check.Equal("building:inn", director.CurrentBucketId, "discrete building switches after 0.6s");
    for (int i = 0; i < 30; i++) director.Update(0.1, inn, ducked: true);
    float expectedDucked = catalog.Defaults.MusicVolume * catalog.Defaults.DuckGain;
    Check.That(Math.Abs(sink.LatestVolume - expectedDucked) < 0.01f, $"ducked volume ({sink.LatestVolume:F3}) approaches {expectedDucked:F3}");

    // Cue interrupts and explicit Resume restores contextual playback & disposes cue voice/clip (R11719-2)
    Check.That(director.Cue("t-trimmed"), "cue starts");
    Check.Equal("t-trimmed", director.CurrentTrackId, "cue becomes active track");
    for (int i = 0; i < 30; i++) director.Update(0.1, inn, ducked: false);
    float expectedTrimmed = catalog.Defaults.MusicVolume * MathF.Pow(10f, -6f / 20f);
    Check.That(Math.Abs(sink.LatestVolume - expectedTrimmed) < 0.02f, $"gainDb=-6 attenuates ({sink.LatestVolume:F3} vs {expectedTrimmed:F3})");
    director.Resume();
    Check.Equal("building:inn", director.CurrentBucketId, "resume keeps interrupted bucket");
    Check.Equal("t-inn", director.CurrentTrackId, "resume immediately starts interrupted bucket track");
    for (int i = 0; i < 26; i++) director.Update(0.1, inn, ducked: false);
    Check.Equal(1u, sink.ActiveVoices, "cue voice disposed after resume crossfade");
    Check.Equal(1, director.RetainedClipCount, "cue clip released after resume crossfade");
    Check.Equal("t-inn.ogg", string.Join(",", sink.ActiveFiles), "only restored inn file remains active after resume");

    // Looping cue stays active past duration until Resume, then restores contextual playback & disposes loop cue
    Check.That(director.Cue("t-cue-loop"), "looping cue starts");
    Check.Equal("t-cue-loop", director.CurrentTrackId, "looping cue becomes active track");
    Check.That(sink.LatestLooping, "looping cue opens voice with loop=true");
    for (int i = 0; i < 50; i++) director.Update(0.1, inn, ducked: false); // > 4s duration
    Check.Equal("t-cue-loop", director.CurrentTrackId, "looping cue stays playing past duration while active");
    director.Resume();
    Check.Equal("t-inn", director.CurrentTrackId, "resume stops looping cue and starts inn track");
    for (int i = 0; i < 26; i++) director.Update(0.1, inn, ducked: false);
    Check.Equal(1u, sink.ActiveVoices, "looping cue voice disposed after resume crossfade");
    Check.Equal(1, director.RetainedClipCount, "looping cue clip released after resume crossfade");
    Check.Equal("t-inn.ogg", string.Join(",", sink.ActiveFiles), "only restored inn file remains active after looping cue");

    // Natural completion of non-looping cue immediately disposes cue and restores interrupted music
    Check.That(director.Cue("t-trimmed"), "finite cue starts");
    for (int i = 0; i < 26; i++) director.Update(0.1, inn, ducked: false); // finish fade-out of inn before cue ends
    for (int i = 0; i < 25; i++) director.Update(0.1, inn, ducked: false); // 5.1s > 5.0s cue duration
    Check.Equal("building:inn", director.CurrentBucketId, "finite cue restores interrupted bucket on natural end");
    Check.Equal("t-inn", director.CurrentTrackId, "finite cue immediately restores interrupted track on natural end");
    Check.Equal(1u, sink.ActiveVoices, "finished cue voice immediately disposed");
    Check.Equal(1, director.RetainedClipCount, "finished cue clip immediately released");
    Check.Equal("t-inn.ogg", string.Join(",", sink.ActiveFiles), "only restored inn file active after natural cue completion");

    // Cue interrupting silence restores cleanly to silence on Resume
    MusicPlace silentCave = new(UndergroundKind: "cave", Biome: MapBiome.TemperateForest);
    for (int i = 0; i < 7; i++) director.Update(0.1, silentCave, ducked: false);
    for (int i = 0; i < 26; i++) director.Update(0.1, silentCave, ducked: false);
    Check.Equal((string?)null, director.CurrentBucketId, "underground cave isolates to silence");
    Check.Equal(0u, sink.ActiveVoices, "no voices active in silent cave");
    Check.That(director.Cue("t-cue-loop"), "cue starts over silence");
    Check.Equal("t-cue-loop", director.CurrentTrackId, "cue plays over silence");
    director.Resume();
    Check.Equal((string?)null, director.CurrentBucketId, "resume restores silent bucket");
    Check.Equal((string?)null, director.CurrentTrackId, "resume clears active cue track when restoring silence");
    for (int i = 0; i < 26; i++) director.Update(0.1, silentCave, ducked: false);
    Check.Equal(0u, sink.ActiveVoices, "cue over silence disposes voice after fade");
    Check.Equal(0, director.RetainedClipCount, "cue over silence releases clip after fade");
});

Check.Section("site-seeded playlists preserve siteSeed at rotation and visit all playable tracks (R11719-9)", () =>
{
    MusicCatalog catalog = BuildPopulatedCatalog(
        ("t-cave-1", "t-cave-1.ogg", 5, 0f, false),
        ("t-cave-2", "t-cave-2.ogg", 5, 0f, false),
        ("t-cave-3", "t-cave-3.ogg", 5, 0f, false));
    FakeTrackSource source = new(["t-cave-1.ogg", "t-cave-2.ogg", "t-cave-3.ogg"]);
    FakeVoiceSink sink = new();
    using MusicDirector director = new(catalog, source, sink, () => 0.0);

    MusicPlace caveA = new(UndergroundKind: "cave", SiteSeed: 987654321L);
    director.Update(0.1, caveA, ducked: false);
    Check.Equal("underground:cave", director.CurrentBucketId, "site-seeded cave starts");
    List<string> firstCycleA = [director.CurrentTrackId!];

    for (int cycle = 0; cycle < 2; cycle++)
    {
        for (int i = 0; i < 60; i++) director.Update(0.1, caveA, ducked: false); // finish 5s track -> enters gap
        for (int i = 0; i < 130; i++) director.Update(0.1, caveA, ducked: false); // finish 12s gap -> starts next track
        firstCycleA.Add(director.CurrentTrackId!);
    }

    Check.Equal(3, firstCycleA.Distinct(StringComparer.Ordinal).Count(),
        $"all 3 tracks visited in site-seeded cave playlist (played: {string.Join(",", firstCycleA)})");

    // Replaying with the exact same site seed reproduces the exact same deterministic order;
    // changing siteSeed yields its own deterministic order without losing seed across rotations.
    List<string> repeatA = [];
    {
        using MusicDirector mirror = new(catalog, source, new FakeVoiceSink(), () => 0.0);
        mirror.Update(0.1, caveA, ducked: false);
        repeatA.Add(mirror.CurrentTrackId!);
        for (int cycle = 0; cycle < 2; cycle++)
        {
            for (int i = 0; i < 60; i++) mirror.Update(0.1, caveA, ducked: false);
            for (int i = 0; i < 130; i++) mirror.Update(0.1, caveA, ducked: false);
            repeatA.Add(mirror.CurrentTrackId!);
        }
    }
    Check.Equal(string.Join(",", firstCycleA), string.Join(",", repeatA), "site-seeded playlist sequence is deterministic for same seed");

    // Verify finding a seed whose sequence differs from firstCycleA
    bool foundDistinctOrder = false;
    for (long altSeed = 1; altSeed <= 20; altSeed++)
    {
        using MusicDirector alt = new(catalog, source, new FakeVoiceSink(), () => 0.0);
        MusicPlace placeAlt = new(UndergroundKind: "cave", SiteSeed: altSeed);
        alt.Update(0.1, placeAlt, ducked: false);
        List<string> seqAlt = [alt.CurrentTrackId!];
        for (int cycle = 0; cycle < 2; cycle++)
        {
            for (int i = 0; i < 60; i++) alt.Update(0.1, placeAlt, ducked: false);
            for (int i = 0; i < 130; i++) alt.Update(0.1, placeAlt, ducked: false);
            seqAlt.Add(alt.CurrentTrackId!);
        }
        Check.Equal(3, seqAlt.Distinct(StringComparer.Ordinal).Count(), $"alt seed {altSeed} visits all 3 tracks");
        if (!seqAlt.SequenceEqual(firstCycleA))
        {
            foundDistinctOrder = true;
            break;
        }
    }
    Check.That(foundDistinctOrder, "different site seeds produce distinct deterministic rotations");
});

Check.Section("missing music.rpak stays silent without throwing", () =>
{
    MusicCatalog catalog = BuildPopulatedCatalog(("t-sunny", "t-sunny.ogg", 60, 0f, false));
    FakeVoiceSink sink = new();
    using MusicDirector director = new(catalog, source: null, sink);
    director.Update(0.1, new MusicPlace(Biome: MapBiome.Grassland), ducked: false);
    Check.Equal((string?)null, director.CurrentBucketId, "stays silent when music.rpak is absent");
    Check.Equal(0u, sink.ActiveVoices, "creates no voices when absent");
});

return Check.Finish("music");

static MusicCatalog BuildPopulatedCatalog(params (string Id, string File, double Duration, float GainDb, bool Loopable)[] tracks)
{
    string raw = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Content", "music", "catalog.json"));
    JsonObject root = JsonNode.Parse(raw)!.AsObject();
    JsonObject trackObj = root["tracks"]!.AsObject();
    JsonObject buckets = root["buckets"]!.AsObject();

    buckets["settlement:port/night"] = new JsonObject
    {
        ["label"] = "Port · Night",
        ["group"] = "settlement",
        ["fallback"] = "settlement:port",
        ["fallThrough"] = true,
        ["tracks"] = new JsonArray(),
    };

    buckets["underground:cave/night"] = new JsonObject
    {
        ["label"] = "Cave · Night",
        ["group"] = "underground",
        ["fallback"] = "underground:default",
        ["fallThrough"] = false,
        ["tracks"] = new JsonArray(),
    };

    foreach ((string id, string file, double duration, float gainDb, bool loopable) in tracks)
    {
        trackObj[id] = new JsonObject
        {
            ["title"] = id,
            ["file"] = file,
            ["durationSeconds"] = duration,
            ["gainDb"] = gainDb,
            ["loopable"] = loopable,
        };
    }

    void Assign(string bucket, string trackId)
    {
        if (trackObj.ContainsKey(trackId) && buckets[bucket] is JsonObject b)
            b["tracks"]!.AsArray().Add(trackId);
    }

    Assign("region:default/sunny", "t-sunny");
    Assign("region:default/sunny", "t-sunny-1");
    Assign("region:default/sunny", "t-sunny-2");
    Assign("region:default/night", "t-night");
    Assign("region:default/snow", "t-snow");
    Assign("region:canyon/sunny", "t-canyon");
    Assign("poi:ruin-canyon", "t-ruin-canyon");
    Assign("settlement:port", "t-port");
    Assign("settlement:port/night", "t-port-night");
    Assign("settlement:default", "t-settle");
    Assign("building:inn", "t-inn");
    Assign("underground:cave", "t-cave-1");
    Assign("underground:cave", "t-cave-2");
    Assign("underground:cave", "t-cave-3");
    Assign("underground:cave/night", "t-cave-night");
    Assign("underground:foul-sump", "t-sump");
    Assign("event:title", "t-title");
    Assign("weather:glass", "t-glass");

    return MusicCatalog.Parse(root.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
}

sealed class FakeTrackSource(IEnumerable<string> files) : IMusicTrackSource
{
    private readonly HashSet<string> set = new(files, StringComparer.OrdinalIgnoreCase);
    public bool Available => true;
    public string Status => "fake";
    public IReadOnlyList<string> Files => [.. set];
    public bool CanPlay(string file) => set.Contains(file);
    public AudioClip? OpenClip(IAudioService audio, string file) => null;
    public void Dispose() { }
}

sealed class FakeVoiceSink : IMusicVoiceSink
{
    private readonly List<FakeVoice> voices = [];
    public float LatestVolume { get; private set; }
    public bool LatestLooping { get; private set; }
    public uint ActiveVoices => (uint)voices.Count(v => !v.Disposed);
    public IReadOnlyList<string> ActiveFiles => [.. voices.Where(v => !v.Disposed).Select(v => v.File)];

    public IMusicClipHandle? OpenClip(string file) => new FakeClip(file);

    public IMusicVoiceHandle? CreateVoice(IMusicClipHandle clip, float volume, bool looping)
    {
        string file = clip is FakeClip fc ? fc.File : string.Empty;
        FakeVoice voice = new(this, file, volume);
        voices.Add(voice);
        LatestVolume = volume;
        LatestLooping = looping;
        return voice;
    }

    private sealed class FakeClip(string file) : IMusicClipHandle
    {
        internal string File { get; } = file;
        public void Dispose() { }
    }

    private sealed class FakeVoice(FakeVoiceSink owner, string file, float volume) : IMusicVoiceHandle
    {
        internal string File { get; } = file;
        internal bool Disposed { get; private set; }
        public void SetVolume(float next)
        {
            volume = next;
            owner.LatestVolume = next;
        }
        public void Dispose() => Disposed = true;
    }
}
