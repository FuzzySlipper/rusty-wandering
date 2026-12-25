namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// A river channel's size and speed from its flow Q (m³/s; <see cref="WaterBudget"/>). The size comes from
/// <see cref="RiverShaping.Water"/> (#9874). Speed follows Manning's rule for a natural channel (#9875).
/// </summary>
internal static class RiverGeometry
{
    internal static double MinimumHalfWidth => RiverShaping.Water.LeastHalfWidth;
    internal static double MinimumDepth => RiverShaping.Water.LeastDepth;

    /// <summary>Manning's roughness for a winding natural channel with some weeds and stones.</summary>
    private const double Roughness = 0.035;

    /// <summary>Mean speeds are kept between a slack lowland river's and a mountain torrent's (m/s).</summary>
    private const double SlowestVelocity = 0.2, FastestVelocity = 3;

    internal static double HalfWidth(double flow) => RiverShaping.Water.HalfWidth(flow);

    internal static double Depth(double flow) => RiverShaping.Water.Depth(flow);

    /// <summary>The gentlest gradient a stage is worked at: a filled flat still drains, if slowly.</summary>
    private const double GentlestGradient = 1e-4;

    /// <summary>
    /// The water's depth (m) when a channel of this width at this gradient carries a flow, by Manning's
    /// rule for a wide channel: Q = W·d^(5/3)·√S / n. A reach's bankfull stage is this at its bankfull
    /// flow, and its bank the rise from its mean flow's stage (#9875 review): wider or steeper channels
    /// rise less for the same flood.
    /// </summary>
    internal static double Stage(double flow, double width, double gradient) =>
        Math.Pow(Math.Max(0, flow) * Roughness / (Math.Max(width, 2 * MinimumHalfWidth) * Math.Sqrt(Math.Max(gradient, GentlestGradient))), 3.0 / 5.0);

    /// <summary>Mean velocity (m/s) at a depth and gradient, the channel taken as wide and shallow (its radius its depth).</summary>
    internal static double Velocity(double depth, double gradient) =>
        Math.Clamp(Math.Pow(depth, 2.0 / 3.0) * Math.Sqrt(Math.Max(0, gradient)) / Roughness, SlowestVelocity, FastestVelocity);
}
