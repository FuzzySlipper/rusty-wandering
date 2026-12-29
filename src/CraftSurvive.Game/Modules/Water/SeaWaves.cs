namespace CraftSurvive.Game.Modules.Water;

/// <summary>
/// What a point of water takes of the wind regardless of current conditions: how far the wind blows over water to reach it
/// (metres), how much of the open sea's swell reaches it (0 to 1), and how much shore depth it has (0 to 1,
/// <see cref="WaterWaveSettings.Coverage"/>).
/// </summary>
internal readonly record struct WaveExposure(double FetchMetres, double Swell, double Coverage)
{
    internal static WaveExposure Still => new(0, 0, 0);
}

/// <summary>
/// Fetch-limited wind-wave growth (JONSWAP) for overland lake windbinding (<see cref="Travel.Windbound"/>) and lake/river
/// diagnostics (#9902, #12715). Open-sea visual and gameplay waves are evaluated by the Engine's <c>engine.Ocean</c> service
/// (<see cref="WorldOcean"/>), not custom wave trains here. Engine-free.
/// </summary>
internal static class SeaWaves
{
    internal const double Gravity = 9.81;

    /// <summary>Fetch-limited growth: Hs = HeightGrowth·U·√(F/g), and gTp/U = PeriodGrowth·(gF/U²)^⅓.</summary>
    internal const double HeightGrowth = 1.6e-3, PeriodGrowth = 0.286;

    /// <summary>A fully developed sea: Hs = DevelopedHeight·U²/g, and a peak period of DevelopedPeriod·U/g.</summary>
    internal const double DevelopedHeight = 0.21, DevelopedPeriod = 7.16;

    /// <summary>Cap on the analytical lake significant wave height (metres) used for windbinding and readouts.</summary>
    internal const double MaximumHeight = 1.0;

    /// <summary>Shortest representative chop wavelength (metres) when wind or fetch is negligible.</summary>
    internal const double MinimumWavelength = 4.0;

    /// <summary>Fetch below this (metres) raises no waves; it also keeps the growth's logarithms finite.</summary>
    internal const double LeastFetch = 1;

    private const double MetresPerKilometre = 1000;

    /// <summary>A lake's effective fetch (metres): about the distance across it, from its area.</summary>
    internal static double LakeFetchMetres(double areaSquareKilometres) => Math.Sqrt(Math.Max(0, areaSquareKilometres)) * MetresPerKilometre;

    /// <summary>Significant wave height (metres) for a wind (m/s) over a fetch (metres).</summary>
    internal static double SignificantHeight(double wind, double fetch)
    {
        if (wind <= 0 || fetch < LeastFetch) return 0;
        double limited = HeightGrowth * wind * Math.Sqrt(fetch / Gravity);
        double developed = DevelopedHeight * wind * wind / Gravity;
        return Math.Min(MaximumHeight, Math.Min(limited, developed));
    }

    /// <summary>The spectrum's peak wavelength (metres) for a wind over a fetch.</summary>
    internal static double PeakWavelength(double wind, double fetch)
    {
        if (wind <= 0 || fetch < LeastFetch) return MinimumWavelength;
        double limited = PeriodGrowth * wind / Gravity * Math.Cbrt(Gravity * fetch / (wind * wind));
        double period = Math.Min(limited, DevelopedPeriod * wind / Gravity);
        return Gravity * period * period / (2 * Math.PI);
    }
}
