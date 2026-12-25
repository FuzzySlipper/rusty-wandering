using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// A river channel's size and speed from its flow Q (m³/s; <see cref="WaterBudget"/>), with this game's numbers: the size comes from
/// <see cref="RiverShaping.Water"/> (#9874), the stage from <see cref="RiverShaping.Waterways"/> (#9875).
/// </summary>
internal static class RiverGeometry
{
    internal static double MinimumHalfWidth => RiverShaping.Water.LeastHalfWidth;
    internal static double MinimumDepth => RiverShaping.Water.LeastDepth;

    internal static double HalfWidth(double flow) => RiverShaping.Water.HalfWidth(flow);

    internal static double Depth(double flow) => RiverShaping.Water.Depth(flow);

    /// <summary>
    /// The water's depth (m) when a channel of this width at this gradient carries a flow (<see cref="WaterwaySettings.Stage"/>). A
    /// reach's bank is the rise from its mean flow's stage to its full flow's (#9875 review).
    /// </summary>
    internal static double Stage(double flow, double width, double gradient) => RiverShaping.Waterways.Stage(flow, Math.Max(width, 2 * MinimumHalfWidth), gradient);

    /// <summary>Mean velocity (m/s) at a depth and gradient, the channel taken as wide and shallow (its radius its depth).</summary>
    internal static double Velocity(double depth, double gradient) => RiverShaping.Waterways.Velocity(depth, gradient);
}
