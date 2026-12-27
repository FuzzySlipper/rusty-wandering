using System.Numerics;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Testing;
using WeatherFront = CraftSurvive.Game.Modules.Weather.WeatherFront;

/// <summary>
/// Engine weather map hand-over checks (#12358): verifies the clean seam between pure <see cref="WeatherField"/>
/// and <see cref="WeatherMapBridge"/>, 16-hour track lookback, coarse land &amp; seasonal temperature hand-over,
/// windward vs leeward ridge rain-shadow modulation, local wetness &amp; snowfall modulation, sandstorm/glass-storm
/// isolation, dawn valley fog toggle with zero gameplay penalties, and post-jump refresh.
/// </summary>
internal static class WeatherMapChecks
{
    private const ulong Seed = 0x12358UL;
    private const double WindEast = 0d; // +X wind crossing a north-south ridge along x = 0.
    private const int RidgeWorldSize = 32_768;

    /// <summary>
    /// Synthetic ridge world: flat western plain (-x), 1,250 m north-south ridge along x = 0,
    /// sheltered valley bowl to the east (+x), and lower hills beyond so cold air pools at dawn.
    /// </summary>
    private static WorldMap CreateRidgeMap(double baseTemperature = 0.58)
    {
        TerrainConfiguration config = new(Seed, RidgeWorldSize);
        MapGrid grid = MapGrid.For(RidgeWorldSize);
        float[] elevation = new float[grid.Count];
        float[] temperature = new float[grid.Count];
        float[] moisture = new float[grid.Count];
        float[] hardness = new float[grid.Count];
        float[] discharge = new float[grid.Count];
        bool[] sinks = new bool[grid.Count];

        for (int i = 0; i < grid.Count; i++)
        {
            double x = grid.X(i);
            double ridge = 240d * Math.Exp(-Math.Pow(x / 2_800d, 2));
            double eastWall = 90d * Math.Exp(-Math.Pow((x - 10_500d) / 2_500d, 2));
            double plain = x < -13_000d ? -12d : 40d;
            elevation[i] = (float)Math.Clamp(plain + ridge + eastWall, GenerationConstants.MinimumTerrainHeight, WorldMap.MaximumElevation);
            temperature[i] = (float)baseTemperature;
            moisture[i] = 0.65f;
            hardness[i] = 0.5f;
        }

        MapFields fields = new(grid, elevation, temperature, moisture, hardness, discharge, sinks);
        return new WorldMap(config, fields);
    }

    private static WeatherLandRequest CreateTallRidgeLand()
    {
        const double cell = 512d;
        const int size = 64; // 32.7 km across
        double corner = -(size * cell) / 2d;
        float[] heights = new float[size * size];
        for (int iz = 0; iz < size; iz++)
        {
            for (int ix = 0; ix < size; ix++)
            {
                double x = corner + ((ix + 0.5d) * cell);
                double ridge = 1_300d * Math.Exp(-Math.Pow(x / 3_000d, 2));
                double eastRim = 550d * Math.Exp(-Math.Pow((x - 11_000d) / 2_600d, 2));
                heights[(iz * size) + ix] = (float)(80d + ridge + eastRim);
            }
        }

        return new WeatherLandRequest(corner, corner, cell, size, size, heights);
    }

    internal static void Run()
    {
        // 1. Seam purity: WeatherField remains pure C# and produces identical fronts bit-for-bit.
        WorldMap ridgeMap = CreateRidgeMap();
        WeatherField fieldA = new(Seed, WindEast, 200_000, 1_800, ridgeMap.Broad);
        WeatherField fieldB = new(Seed, WindEast, 200_000, 1_800, ridgeMap.Broad);
        for (int h = 0; h < 72; h += 6)
        {
            EnvironmentSample sa = fieldA.Sample(0, 0, h);
            EnvironmentSample sb = fieldB.Sample(0, 0, h);
            Check.That(sa.Channels == sb.Channels && sa.Effects == sb.Effects && sa.Fronts.Count == sb.Fronts.Count,
                $"WeatherField stays deterministic and decoupled from engine.Weather at h={h}");
        }

        // 2. Coarse land hand-over clamps ocean floor to WaterLevel so underwater basins never pool fog.
        WeatherLandRequest builtLand = WeatherMapBridge.BuildLand(ridgeMap);
        Check.That(builtLand.Width > 0 && builtLand.Depth > 0 && builtLand.Cell == WeatherMapBridge.RegionalCellMetres,
            $"BuildLand produces a {builtLand.Width}x{builtLand.Depth} coarse grid at {builtLand.Cell} m cells");
        Check.That(builtLand.Heights.Span.ToArray().All(h => h >= GenerationConstants.WaterLevel),
            "BuildLand clamps every cell height to at least WaterLevel");

        // 3. Sandstorm and glass storm hand cloud/wind only (Rain = 0, Fog = 0) and glass harm stays unblocked by hills (Q6).
        WeatherBrings sandBrings = WeatherMapBridge.BringsFor(WeatherKinds.Sandstorm);
        WeatherBrings glassBrings = WeatherMapBridge.BringsFor(WeatherKinds.GlassStorm);
        WeatherBrings rainBrings = WeatherMapBridge.BringsFor(WeatherKinds.RainFront);
        Check.That(sandBrings.Rain == 0f && sandBrings.Fog == 0f && sandBrings.Cover > 0f && sandBrings.Gust > 0f,
            "sandstorm passes cloud and wind only (Rain=0, Fog=0)");
        Check.That(glassBrings.Rain == 0f && glassBrings.Fog == 0f && glassBrings.Cover > 0f && glassBrings.Gust > 0f,
            "glass storm passes cloud and wind only (Rain=0, Fog=0)");
        Check.That(rainBrings.Rain >= 3f && rainBrings.Cover > 0.9f,
            "rain front passes full cloud and rain intensity");

        WeatherField glassField = new(Seed, WindEast, 200_000, 1_800, ridgeMap.Broad);
        glassField.Summon(WeatherKinds.GlassStorm, 0, 0, 50);
        WeatherTrack[] glassTracks = WeatherMapBridge.BuildTracks(glassField, 0, 0, 50);
        Check.That(!glassTracks.Any(t => t.Brings == glassBrings),
            "BuildTracks keeps arcane glass storms off engine.Weather so volumetric Cumulonimbus CloudRegions carry them (#12379)");
        EnvironmentSample glassSample = glassField.Sample(0, 0, 50);
        EnvironmentEffects glassLee = WeatherMapBridge.ApplyHillsEffects(glassSample, 0.35);
        EnvironmentEffects glassWind = WeatherMapBridge.ApplyHillsEffects(glassSample, 2.5);
        Check.That(glassSample.Effects.Harm > 5d && glassLee.Harm == glassSample.Effects.Harm && glassWind.Harm == glassSample.Effects.Harm,
            "glass storm cutting wounds are never reduced or amplified by hills (Q6)");
        Check.That(glassLee.TravelCost == glassSample.Effects.TravelCost && glassLee.SupplyUse == glassSample.Effects.SupplyUse && glassLee.EventRisk == glassSample.Effects.EventRisk,
            "journey costs, supplies and event risk stay on fronts (Q2)");

        // 4. 16-hour track lookback & seasonal temperature hand-over (Q5).
        WeatherField historyField = new(Seed, WindEast, 200_000, 1_800, ridgeMap.Broad);
        WeatherFront pastRain = historyField.Summon(WeatherKinds.RainFront, 0, 0, 100);
        double sixHoursAfterEnd = pastRain.EndHours + 6d;
        Check.That(!pastRain.Alive(sixHoursAfterEnd), "past rain front has already ended 6 h ago");
        WeatherTrack[] historyTracks = WeatherMapBridge.BuildTracks(historyField, 0, 0, sixHoursAfterEnd);
        Check.That(historyTracks.Any(t => Math.Abs(t.BornHours - pastRain.BirthHours) < 1e-6),
            "BuildTracks includes rain fronts from the last 16 game hours so wet ground survives loads and clock jumps");

        WeatherFair warmFair = WeatherMapBridge.BuildFair(historyField, ridgeMap, 0, 0, 100, valleyFogStrength: 0.75f);
        WorldMap coldMap = CreateRidgeMap(baseTemperature: 0.08);
        WeatherField coldField = new(Seed, WindEast, 200_000, 1_800, coldMap.Broad);
        WeatherFair coldFair = WeatherMapBridge.BuildFair(coldField, coldMap, 0, 0, 100, valleyFogStrength: 0f);
        Check.That(warmFair.Temperature > 10f && coldFair.Temperature < 0f,
            $"seasonal fair temperature distinguishes warm rain ({warmFair.Temperature:F1} C) from freezing snow ({coldFair.Temperature:F1} C)");
        Check.That(MathF.Abs(warmFair.ValleyFog - 0.75f) < 1e-5f && coldFair.ValleyFog == 0f,
            "BuildFair forwards valley fog strength verbatim (0 turns it off)");

        // 5. Real Engine IWeatherService over a ridge: windward > leeward rain & wetness, rain shadow >= ~1/3,
        //    SnowCover near-map hill modulation vs far fallback, dawn valley fog toggle, and clock jump refresh.
        string root = Path.Combine(Path.GetTempPath(), "craft-weather-map-" + Guid.NewGuid().ToString("N"));
        try
        {
            using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = root });
            host.Call(engine =>
            {
                // First exercise WeatherMapBridge end-to-end with the regional ridgeMap and a tall 1,300 m ridge.
                WeatherField field = new(Seed, WindEast, 200_000, 1_800, ridgeMap.Broad);
                using WeatherMapBridge bridge = new(engine.Weather, field, ridgeMap, () => null);
                bridge.Start(0, 0, 12, 24d / 1200d, show: true, WeatherMapBridge.DefaultGroundFogColor);

                // Replace with the 1,300 m tall ridge land to verify pronounced windward/leeward contrast and valley fog pooling.
                engine.Weather.SetLand(CreateTallRidgeLand());
                engine.Weather.SetFair(WeatherFair.Mild with { Wind = new Vector2(3f, 0f), Temperature = 18f, ValleyFog = 1f });

                // Summon a rain front over the ridge at hour 36 (noon, day 2).
                double stormHour = 36d;
                field.Summon(WeatherKinds.RainFront, 0, 0, stormHour);
                WeatherTrack[] tracks = WeatherMapBridge.BuildTracks(field, 0, 0, stormHour);
                engine.Weather.SetFronts(tracks);
                engine.Weather.SetClock(new WeatherClock(stormHour, 0d));

                // Windward slope faces west (-x, wind blowing +X); leeward rain shadow lies east (+x) behind the crest.
                WeatherAir windward = engine.Weather.Ask(-2_600, 0, stormHour);
                WeatherAir leeward = engine.Weather.Ask(3_600, 0, stormHour);
                Console.WriteLine(FormattableString.Invariant(
                    $"ridge weather (h={stormHour:F0}): windward rain={windward.Rain:F2}mm/h share={windward.RainShare:F2} wet={windward.Wet:F2} | leeward rain={leeward.Rain:F2}mm/h share={leeward.RainShare:F2} wet={leeward.Wet:F2}"));

                Check.That(windward.RainShare > 1.15f, $"windward slope amplifies rain (share={windward.RainShare:F2})");
                Check.That(leeward.RainShare < 0.80f && leeward.RainShare >= 0.34f,
                    $"leeward rain shadow reduces rain but keeps at least ~1/3 (share={leeward.RainShare:F2})");
                Check.That(windward.Rain > leeward.Rain * 1.5f,
                    $"windward receives substantially more rain than leeward ({windward.Rain:F2} vs {leeward.Rain:F2} mm/h)");
                Check.That(windward.Wet > leeward.Wet,
                    $"local ground wetness is higher on the windward slope than behind the ridge ({windward.Wet:F2} vs {leeward.Wet:F2})");

                // Rules check (Q1, Q2): local precipitation & wetting follow RainShare (capped on 0..1 rain scale),
                // while route forecast stays strictly on WeatherField fronts.
                EnvironmentSample frontAtWindward = field.Sample(-2_600, 0, stormHour);
                EnvironmentSample frontAtLeeward = field.Sample(3_600, 0, stormHour);
                EnvironmentChannels localWindward = WeatherMapBridge.ApplyHills(frontAtWindward, windward.RainShare);
                EnvironmentChannels localLeeward = WeatherMapBridge.ApplyHills(frontAtLeeward, leeward.RainShare);
                EnvironmentEffects fxWindward = WeatherMapBridge.ApplyHillsEffects(frontAtWindward, windward.RainShare);
                EnvironmentEffects fxLeeward = WeatherMapBridge.ApplyHillsEffects(frontAtLeeward, leeward.RainShare);
                Check.That(localWindward.Precipitation > localLeeward.Precipitation && localWindward.Precipitation <= 1d,
                    $"local precipitation follows hills and caps at 1.0 ({localWindward.Precipitation:F2} vs {localLeeward.Precipitation:F2})");
                Check.That(fxWindward.Wetting > fxLeeward.Wetting && fxWindward.Wetting <= WeatherKinds.RainFront.Effects.Wetting * 1.26d,
                    $"local wetting follows hills and stays within 1.25x for a full rain front ({fxWindward.Wetting:F2} vs {fxLeeward.Wetting:F2})");
                Check.That(fxWindward.TravelCost == frontAtWindward.Effects.TravelCost && fxLeeward.TravelCost == frontAtLeeward.Effects.TravelCost,
                    "journey travel cost stays on the fronts");

                // Forecast still names the rain front word-for-word on the leeward side (Q1).
                TravelRoute leeRoute = new("leeward", [new Vector2(3_600, 0), new Vector2(4_600, 0)], [2d]);
                IReadOnlyList<(WeatherFront Front, double After)> forecast = RouteForecast.Encounters(
                    PartyTravel.Rehearsing(leeRoute, 0, 1), field, stormHour, _ => false);
                Check.That(forecast.Any(e => e.Front.Kind == WeatherKinds.RainFront),
                    "route forecast still announces the rain front over the leeward side");

                // SnowCover near-map hill modulation vs distant fallback (Q3).
                double snowShareWindward = SnowCover.Snowfall(frontAtWindward, Seasons.Freezing - 0.1, windward.RainShare);
                double snowShareLeeward = SnowCover.Snowfall(frontAtLeeward, Seasons.Freezing - 0.1, leeward.RainShare);
                Check.That(snowShareWindward > snowShareLeeward,
                    $"SnowCover snowfall rate is higher on windward slope than leeward ({snowShareWindward:F2} vs {snowShareLeeward:F2})");
                double farFallback = bridge.RainShareAt(100_000, 0, stormHour);
                Check.That(Math.Abs(farFallback - 1d) < 1e-9,
                    $"SnowCover rainShare falls back to 1.0 beyond the near map (got {farFallback:F2})");

                // Dawn valley fog (Q4): clear still night -> fog pools in valley bowl at dawn (hour 6), and ValleyFog = 0 disables it cleanly.
                field.ClearSummoned();
                engine.Weather.SetFronts([]);
                double dawnHour = 54d; // Day 3, 06:00
                engine.Weather.SetFair(WeatherFair.Mild with { Wind = new Vector2(2f, 0f), Temperature = 14f, ValleyFog = 1f });
                WeatherAir valleyFogOn = engine.Weather.Ask(6_000, 0, dawnHour);
                engine.Weather.SetFair(WeatherFair.Mild with { Wind = new Vector2(2f, 0f), Temperature = 14f, ValleyFog = 0f });
                WeatherAir valleyFogOff = engine.Weather.Ask(6_000, 0, dawnHour);
                Console.WriteLine(FormattableString.Invariant(
                    $"dawn valley fog (h={dawnHour:F0} at valley x=6000): on={valleyFogOn.Fog:F5} (top {valleyFogOn.FogTop:F0}m), off={valleyFogOff.Fog:F5}"));
                Check.That(valleyFogOn.Fog > 0.0005f, $"dawn valley fog forms in the sheltered valley after a clear still night ({valleyFogOn.Fog:F5})");
                Check.That(valleyFogOff.Fog == 0f, "setting dawn valley fog strength to 0 disables it completely");
                EnvironmentSample clearDawn = field.Sample(6_000, 0, dawnHour);
                Check.That(clearDawn.Effects == EnvironmentEffects.Neutral,
                    "dawn valley fog imposes zero travel, supply, event, or exposure penalties (Q4)");

                // Time jump (Q5): jumping to 2 hours after a rain storm still yields wet ground from the 16-hour track lookback,
                // and jumping 24 hours past it dries back cleanly (using a desert field so only the summoned storm rains).
                WeatherField jumpField = new(Seed, WindEast, 200_000, 1_800,
                    (_, _) => new MapSample(60, 0.58, 0.05, 0.1, 0), [WeatherKinds.RainFront]);
                using WeatherMapBridge jumpBridge = new(engine.Weather, jumpField, ridgeMap, () => null);
                WeatherFront jumpStorm = jumpField.Summon(WeatherKinds.RainFront, -2_600, 0, 80);
                double afterPass = 92d; // Front has moved east past (-2600, 0), within 16-hour wetness memory.
                Check.That(jumpField.Sample(-2_600, 0, afterPass).Channels.Precipitation == 0d,
                    "rain front has already moved past (-2600, 0) at hour 92");
                jumpBridge.PrepareAfterJump(-2_600, 0, afterPass, 0d, show: true, WeatherMapBridge.DefaultGroundFogColor);
                float wetAfterJump = jumpBridge.CurrentAir.Wet;
                jumpBridge.PrepareAfterJump(-2_600, 0, 120d, 0d, show: true, WeatherMapBridge.DefaultGroundFogColor);
                float dryMuchLater = jumpBridge.CurrentAir.Wet;
                Check.That(wetAfterJump > 0.05f && dryMuchLater < 0.05f,
                    $"clock jump preserves recent wetness from 16 h tracks ({wetAfterJump:F2}) and dries after 24 h ({dryMuchLater:F2})");

                // Bridge valley fog toggle updates ValleyFogStrength live and disables dawn fog cleanly.
                jumpField.ClearSummoned();
                jumpBridge.PrepareAfterJump(6_000, 0, dawnHour, 0d, show: true, WeatherMapBridge.DefaultGroundFogColor);
                jumpBridge.SetValleyFog(0f, 6_000, 0, dawnHour, 0d);
                Check.That(jumpBridge.ValleyFogStrength == 0f && jumpBridge.CurrentAir.Fog == 0f,
                    "bridge.SetValleyFog(0) disables dawn valley fog cleanly");

                // 6. R12358-2: New snow cells settling 3 days after a snowstorm over a ridge get the exact same
                //    RainShare (with the storm's cross-ridge gust & direction) and snow depth as live tracking.
                VerifyHistoricalSnowCatchUpOverRidge(engine);
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void VerifyHistoricalSnowCatchUpOverRidge(IEngineContext engine)
    {
        // Cold ridge world with north-south crest along x = 0. A snowstorm blows east (+X) across the ridge
        // at hour 60, then ends long before the party arrives at hour 140 (> 2 days later, outside the 16 h window).
        WorldMap coldRidgeMap = CreateRidgeMap(baseTemperature: 0.08);
        WeatherField snowField = new(Seed, WindEast, 200_000, 1_800,
            (_, _) => new MapSample(80, 0.08, 0.05, 0.1, 0), [WeatherKinds.Snowstorm]);
        double stormMid = 60d;
        WeatherFront oldSnow = snowField.Summon(WeatherKinds.Snowstorm, 0, 0, stormMid);
        double arrivalHour = oldSnow.EndHours + 60d; // 2.5 days after the storm ended (> 16 h live lookback).
        Check.That(arrivalHour - oldSnow.EndHours > WeatherMapBridge.LookbackHours * 3d,
            "old snowstorm ended well outside the 16 h live lookback window");

        using WeatherMapBridge snowBridge = new(engine.Weather, snowField, coldRidgeMap, () => null);
        snowBridge.Start(0, 0, arrivalHour, 0d, show: true, WeatherMapBridge.DefaultGroundFogColor);
        // Install the tall north-south ridge land and a fair wind blowing north (parallel to the ridge) so
        // the storm's eastbound 11 m/s gust changes RainShare dramatically vs fair wind alone.
        engine.Weather.SetLand(CreateTallRidgeLand());
        engine.Weather.SetFair(WeatherFair.Mild with { Wind = new Vector2(0f, -3f), Temperature = -8f, ValleyFog = 0f });

        // Reference query with the old storm front explicitly present in SetFronts.
        WeatherTrack[] explicitOld = WeatherMapBridge.BuildTracksAt(snowField, -2_600, 0, stormMid);
        Check.That(explicitOld.Length == 1, "BuildTracksAt finds the historical snowstorm at stormMid");
        engine.Weather.SetFronts(explicitOld);
        float expectedWindward = engine.Weather.Ask(-2_600, 0, stormMid).RainShare;
        float expectedLeeward = engine.Weather.Ask(3_600, 0, stormMid).RainShare;

        // Without the old storm in SetFronts (only fair wind parallel to ridge), RainShare would lose the ridge effect.
        engine.Weather.SetFronts([]);
        float fairOnlyWindward = engine.Weather.Ask(-2_600, 0, stormMid).RainShare;
        Check.That(MathF.Abs(expectedWindward - fairOnlyWindward) > 0.25f,
            $"cross-ridge storm gust shifts windward RainShare strongly vs parallel fair wind ({expectedWindward:F2} vs {fairOnlyWindward:F2})");

        // Now prepare the bridge at arrivalHour (live 16 h tracks do NOT include oldSnow) and query RainShareAt at stormMid.
        snowBridge.PrepareAfterJump(0, 0, arrivalHour, 0d, show: true, WeatherMapBridge.DefaultGroundFogColor);
        engine.Weather.SetFair(WeatherFair.Mild with { Wind = new Vector2(0f, -3f), Temperature = -8f, ValleyFog = 0f });
        WeatherTrack[] liveAtArrival = WeatherMapBridge.BuildTracks(snowField, 0, 0, arrivalHour, WeatherMapBridge.TrackRangeFor(coldRidgeMap, snowField));
        Check.That(!liveAtArrival.Any(t => Math.Abs(t.BornHours - oldSnow.BirthHours) < 1e-6),
            "live 16 h track batch at arrivalHour excludes the 2.5-day-old snowstorm");

        double catchUpWindward = snowBridge.RainShareAt(-2_600, 0, stormMid);
        double catchUpLeeward = snowBridge.RainShareAt(3_600, 0, stormMid);
        Check.That(Math.Abs(catchUpWindward - expectedWindward) < 1e-4,
            $"historical RainShareAt on windward slope matches explicit storm query ({catchUpWindward:F3} vs {expectedWindward:F3})");
        Check.That(Math.Abs(catchUpLeeward - expectedLeeward) < 1e-4,
            $"historical RainShareAt on leeward slope matches explicit storm query ({catchUpLeeward:F3} vs {expectedLeeward:F3})");

        // Live tracks must be restored cleanly after the historical query (live Ask at arrivalHour still sees no storm).
        WeatherAir liveNow = engine.Weather.Ask(-2_600, 0, arrivalHour);
        Check.That(liveNow.Rain == 0f, "live front batch stays restored after historical SnowCover query");

        // End-to-end SnowCover settlement 2.5 days later matches a SnowCover queried with the explicit storm front present.
        SnowCover catchUpCover = new(snowField, snowBridge.RainShareAt);
        double settledWindward = catchUpCover.DepthAt(-2_600, 0, arrivalHour);
        double settledLeeward = catchUpCover.DepthAt(3_600, 0, arrivalHour);

        SnowCover referenceCover = new(snowField, (x, z, h) =>
        {
            engine.Weather.SetFronts(WeatherMapBridge.BuildTracksAt(snowField, x, z, h));
            return Math.Clamp(engine.Weather.Ask(x, z, h).RainShare, WeatherMapBridge.MinimumRainShare, WeatherMapBridge.MaximumRainShare);
        });
        double refWindward = referenceCover.DepthAt(-2_600, 0, arrivalHour);
        double refLeeward = referenceCover.DepthAt(3_600, 0, arrivalHour);

        Console.WriteLine(FormattableString.Invariant(
            $"historical snow settle (h={arrivalHour:F0}): windward={settledWindward:F4}m (ref {refWindward:F4}m), leeward={settledLeeward:F4}m (ref {refLeeward:F4}m)"));
        Check.That(settledWindward > settledLeeward * 1.4d,
            $"settled snow depth is deeper on windward slope than behind ridge ({settledWindward:F4}m vs {settledLeeward:F4}m)");
        Check.That(Math.Abs(settledWindward - refWindward) < 1e-6 && Math.Abs(settledLeeward - refLeeward) < 1e-6,
            "new-cell snow catch-up matches explicit historical-front reference bit-for-bit");
    }
}
