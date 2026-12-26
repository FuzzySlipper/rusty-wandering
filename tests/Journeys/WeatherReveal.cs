using System.Numerics;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Testing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Map-close weather map readiness check (#12358 R12358-1) and climate-jump freezing snap check (#12358 R12358-3):
/// <list type="bullet">
/// <item>Closing the map after travel into rain keeps the view covered while the destination camera drives Engine
/// weather map generation, and reveals only once <see cref="CraftSurviveProduct.SeenWeatherMapDrawn"/> is true.</item>
/// <item>Jumping across the freezing threshold in either direction snaps rain vs snow and frozen puddles
/// immediately using the destination temperature and new hour.</item>
/// </list>
/// </summary>
internal static class WeatherReveal
{
    private static readonly Vector2 Destination = new(-320f, -180f);
    private const ulong Seed = 0x12358UL;
    private const int SplitWorldSize = 32_768;

    internal static void Run()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        // Wait for initial weather map to draw in open play.
        Check.That(trip.Wait(5, until: () => trip.Game.SeenWeatherMapDrawn, asPlayed: true),
            "initial outdoor weather map draws before opening the map");

        // Open the map: Hide() discards the drawn weather map on settle.
        trip.Press("open");
        Check.That(trip.Wait(2, until: () => !trip.Game.SeenWeatherMapDrawn, asPlayed: true),
            "opening the map hides and discards the outdoor weather map");

        // Travel to a destination and summon rain over it before closing the map.
        trip.Ask(game => game.Plan(Destination.X, Destination.Y));
        trip.Press("go");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenParty.Does == "Arrived"),
            $"party arrives at destination: {trip.Game.SeenParty}");
        Vector2 arrival = trip.Game.SeenParty.At;
        trip.Ask(game => { game.SummonRainFrontAt(arrival.X, arrival.Y); return true; });

        // Close the map ("Explore here"): settle the party at destination if needed, then verify cover stays up until Drawn.
        trip.Press("close");
        Check.That(trip.Wait(15, until: () => !trip.Game.SeenMap, asPlayed: true),
            "map closes once destination ground is settled");

        // If the weather worker hasn't finished yet on the close frame, the view MUST remain covered.
        if (!trip.Game.SeenWeatherMapDrawn)
        {
            Check.That(trip.Game.SeenWeatherPreparing,
                "transition cover stays active while the destination weather map is not yet drawn");
        }

        // Advance frame by frame: the cover must NEVER drop while SeenWeatherMapDrawn is still false,
        // and on the exact frame the cover drops, the destination weather map must already be drawn.
        bool revealed = false;
        for (int i = 0; i < 180; i++)
        {
            if (!trip.Game.SeenWeatherPreparing)
            {
                Check.That(trip.Game.SeenWeatherMapDrawn,
                    $"first visible revealed frame already has destination weather map drawn (frame {i})");
                revealed = true;
                break;
            }
            trip.Wait(1d / Expedition.StepsPerSecond, asPlayed: true);
        }

        Check.That(revealed, "transition cover lifts promptly once the destination weather map is drawn");
    }

    /// <summary>Verifies R12358-3: jumping across freezing in both directions snaps rain/snow and frozen puddles immediately.</summary>
    internal static void RunClimateJump()
    {
        string root = Path.Combine(Path.GetTempPath(), "craft-climate-jump-" + Guid.NewGuid().ToString("N"));
        try
        {
            using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = root, Content = Expedition.LoadContent() });
            host.Call(engine =>
            {
                WorldMap splitMap = CreateSplitClimateMap(warmTemp: 0.65, coldTemp: 0.08);
                Vector3 playerAt = new(-4_000f, 60f, 0f);
                WorldTime clock = new(Day: 10, DayFraction: 0.5);
                using DayNightSky sky = new(engine, () => Vector3.Zero);
                using WeatherModule weather = new(
                    engine,
                    splitMap,
                    sky,
                    () => clock,
                    () => 0d,
                    () => playerAt,
                    () => true,
                    () => false,
                    () => null);
                weather.Start();

                // Summon rain fronts over both warm (-4000, 0) and freezing (+4000, 0) destinations.
                weather.Field.Summon(WeatherKinds.RainFront, -4_000, 0, weather.Hours);
                weather.Field.Summon(WeatherKinds.RainFront, 4_000, 0, weather.Hours);
                weather.PrepareForJump();

                Check.That(!weather.IsFreezing && sky.Look.Fall == WeatherFall.Rain && weather.FrozenPuddleShare == 0f,
                    $"warm departure under rain front starts thawed (freezing={weather.IsFreezing}, fall={sky.Look.Fall}, ice={weather.FrozenPuddleShare:F2})");

                // Jump warm -> freezing: must snap immediately to Snow and FrozenPuddleShare == 1 without waiting for SnowModule.
                playerAt = new Vector3(4_000f, 60f, 0f);
                weather.PrepareForJump();
                Check.That(weather.IsFreezing && sky.Look.Fall == WeatherFall.Snow && weather.FrozenPuddleShare == 1f,
                    $"warm -> freezing jump snaps immediately to snow & frozen puddles (freezing={weather.IsFreezing}, fall={sky.Look.Fall}, ice={weather.FrozenPuddleShare:F2})");

                // Jump freezing -> warm: must snap immediately to Rain and FrozenPuddleShare == 0 (thawed puddles).
                playerAt = new Vector3(-4_000f, 60f, 0f);
                weather.PrepareForJump();
                Check.That(!weather.IsFreezing && sky.Look.Fall == WeatherFall.Rain && weather.FrozenPuddleShare == 0f,
                    $"freezing -> warm jump snaps immediately to rain & thawed puddles (freezing={weather.IsFreezing}, fall={sky.Look.Fall}, ice={weather.FrozenPuddleShare:F2})");

                // Seasonal clock jump across freezing at the same spot (near freezing climate: warm in summer, freezing in winter).
                WorldMap seasonalMap = CreateSplitClimateMap(warmTemp: Seasons.Freezing + 0.02, coldTemp: Seasons.Freezing + 0.02);
                WorldTime seasonalClock = new(Day: (long)(Seasons.YearDays * 0.25), DayFraction: 0.5); // peak summer
                Vector3 spot = new(-4_000f, 60f, 0f);
                using DayNightSky seasonalSky = new(engine, () => Vector3.Zero);
                using WeatherModule seasonalWeather = new(
                    engine,
                    seasonalMap,
                    seasonalSky,
                    () => seasonalClock,
                    () => 0d,
                    () => spot,
                    () => true,
                    () => false,
                    () => null);
                seasonalWeather.Start();
                seasonalWeather.Field.Summon(WeatherKinds.RainFront, spot.X, spot.Z, seasonalWeather.Hours);
                seasonalWeather.PrepareForJump();
                Check.That(!seasonalWeather.IsFreezing && seasonalSky.Look.Fall == WeatherFall.Rain && seasonalWeather.FrozenPuddleShare == 0f,
                    "summer at seasonal spot snaps to rain & thawed puddles");

                seasonalClock = new(Day: (long)(Seasons.YearDays * 0.75), DayFraction: 0.5); // peak winter
                seasonalWeather.Field.ClearSummoned();
                seasonalWeather.Field.Summon(WeatherKinds.RainFront, spot.X, spot.Z, seasonalWeather.Hours);
                seasonalWeather.PrepareForJump();
                Check.That(seasonalWeather.IsFreezing && seasonalSky.Look.Fall == WeatherFall.Snow && seasonalWeather.FrozenPuddleShare == 1f,
                    "summer -> winter clock jump snaps immediately to snow & frozen puddles");
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static WorldMap CreateSplitClimateMap(double warmTemp, double coldTemp)
    {
        TerrainConfiguration config = new(Seed, SplitWorldSize);
        MapGrid grid = MapGrid.For(SplitWorldSize);
        float[] elevation = new float[grid.Count];
        float[] temperature = new float[grid.Count];
        float[] moisture = new float[grid.Count];
        float[] hardness = new float[grid.Count];
        float[] discharge = new float[grid.Count];
        bool[] sinks = new bool[grid.Count];

        for (int i = 0; i < grid.Count; i++)
        {
            double x = grid.X(i);
            elevation[i] = (float)Math.Clamp(x < -13_000d ? -12d : 60d, GenerationConstants.MinimumTerrainHeight, WorldMap.MaximumElevation);
            temperature[i] = (float)(x < 0d ? warmTemp : coldTemp);
            moisture[i] = 0.65f;
            hardness[i] = 0.5f;
        }

        return new WorldMap(config, new MapFields(grid, elevation, temperature, moisture, hardness, discharge, sinks));
    }
}
