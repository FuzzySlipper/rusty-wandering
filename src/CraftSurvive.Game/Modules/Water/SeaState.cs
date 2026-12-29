using System.Globalization;
using System.Numerics;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Water;

/// <summary>
/// The wind and swell state driving the Engine's sea (<see cref="WorldOcean"/>, #12715) and lake windbinding (#9902):
/// eases wind speed and direction toward the weather's live wind channel over game hours, maps them to
/// <see cref="OceanConditions"/> for <c>engine.Ocean.SetConditions</c>, and holds diagnostic wind overrides
/// (<see cref="HeldWind"/>) for comparisons and captures. Pure math; Engine-free.
/// </summary>
internal sealed class SeaState
{
    /// <summary>The wind (m/s) in still weather, and what the weather's full wind channel adds: a gale.</summary>
    internal const double CalmWind = 2, GaleWind = 18;

    /// <summary>Waves rise toward a stronger wind, and fall after it, over about this many game hours.</summary>
    internal const double BuildHours = 1;

    /// <summary>Open-sea fetch (metres) handed to <see cref="OceanConditions"/>: long enough for developed swell in storms.</summary>
    internal const float SeaFetchMetres = 60_000f;

    /// <summary>Background open-sea swell (significant height in metres and peak period in seconds) from calm to gale.</summary>
    internal const float CalmSwellHeight = 0.35f, StormSwellHeight = 1.4f;
    internal const float CalmSwellPeriod = 8.0f, StormSwellPeriod = 11.0f;

    /// <summary>Slight bearing offset (radians) between older open-sea swell and local wind waves.</summary>
    internal const float SwellBearingOffsetRadians = 0.25f;

    /// <summary>Horizontal wave orbital carry (1 = natural waves).</summary>
    internal const float WaveChop = 1.0f;

    private const float MinimumDirectionLengthSquared = 1e-6f;

    /// <summary>The wind speed (m/s) the weather's 0-1 wind channel stands for.</summary>
    internal static double WindFor(double windChannel) => CalmWind + (GaleWind * Math.Clamp(windChannel, 0, 1));

    private double hours = double.NaN;
    private bool initialized;

    /// <summary>The wind speed the sea stands to now (m/s), eased toward the weather's.</summary>
    internal double WindSpeed { get; private set; } = CalmWind;

    /// <summary>The unit direction the wind blows toward on the ground plane (world x and z).</summary>
    internal Vector2 Wind { get; private set; } = Vector2.UnitX;

    /// <summary>The sea's clock: seconds of simulation since the session began.</summary>
    internal double Seconds { get; private set; }

    /// <summary>Assisted: a wind speed (m/s) held whatever the weather, for comparisons and captures; null follows the weather.</summary>
    internal double? HeldWind { get; set; }

    /// <summary>
    /// Moves the sea state on by simulation seconds and eases wind speed and direction toward the weather's
    /// live 0-1 wind channel and flow vector over the game hours passed.
    /// </summary>
    internal void Advance(double seconds, double gameHours, double windChannel, Vector2 flow)
    {
        Seconds += Math.Max(0, seconds);
        double target = HeldWind ?? WindFor(windChannel);
        double passed = double.IsNaN(hours) ? double.PositiveInfinity : Math.Max(0, gameHours - hours);
        double ease = 1 - Math.Exp(-passed / BuildHours);
        WindSpeed += (target - WindSpeed) * ease;
        if (HeldWind is double held) WindSpeed = Math.Max(0, held);
        hours = gameHours;

        Vector2 targetDir = flow.LengthSquared() > MinimumDirectionLengthSquared ? Vector2.Normalize(flow) : Wind;
        if (!initialized)
        {
            Wind = targetDir;
            initialized = true;
        }
        else if (ease > 0)
        {
            Vector2 blended = Vector2.Lerp(Wind, targetDir, (float)ease);
            Wind = blended.LengthSquared() > MinimumDirectionLengthSquared ? Vector2.Normalize(blended) : targetDir;
        }
    }

    /// <summary>
    /// Converts the current sea wind and fetch into <see cref="OceanConditions"/> for <c>engine.Ocean</c>,
    /// anchored at <see cref="WorldGen.WaterRules.SeaSurface"/> (<c>Level = 0</c>).
    /// </summary>
    internal OceanConditions ToOceanConditions()
    {
        Vector2 dir = Wind.LengthSquared() > MinimumDirectionLengthSquared ? Vector2.Normalize(Wind) : Vector2.UnitX;
        float speed = (float)Math.Max(0d, WindSpeed);
        float stormShare = (float)Math.Clamp((WindSpeed - CalmWind) / GaleWind, 0d, 1d);
        float swellHeight = float.Lerp(CalmSwellHeight, StormSwellHeight, stormShare);
        float swellPeriod = float.Lerp(CalmSwellPeriod, StormSwellPeriod, stormShare);
        float c = MathF.Cos(SwellBearingOffsetRadians), s = MathF.Sin(SwellBearingOffsetRadians);
        Vector2 swellDir = new((dir.X * c) - (dir.Y * s), (dir.X * s) + (dir.Y * c));
        return new OceanConditions(
            Level: 0f,
            Wind: dir * speed,
            Fetch: SeaFetchMetres,
            SwellHeight: swellHeight,
            SwellPeriod: swellPeriod,
            SwellDirection: swellDir,
            Chop: WaveChop);
    }

    /// <summary>The analytical significant wave height (metres) the wind raises over a lake fetch now.</summary>
    internal double Height(double fetchMetres) => SeaWaves.SignificantHeight(WindSpeed, fetchMetres);

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"wind={WindSpeed:F1}m/s{(HeldWind is null ? "" : " held")} toward={Wind.X:F2},{Wind.Y:F2} clock={Seconds:F1}s");
}
