using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The world's water budget (#9874): how much of the rain reaches the rivers. The map's discharge is
/// rain-weighted area, and rain is relative (about 1 over land), so one runoff figure turns it into
/// real flow, and with it says how far a canoe or a boat can go up a river (<see cref="RiverShaping.Water"/>).
/// </summary>
internal static class WaterBudget
{
    /// <summary>Runoff per unit of relative rain, in metres a year.</summary>
    internal static double RunoffMetresPerYear => RiverShaping.Water.Runoff;

    /// <summary>Mean flow in cubic metres a second from rain-weighted catchment in square kilometres.</summary>
    internal static double Flow(double catchmentSquareKilometres) => RiverShaping.Water.FlowFrom(catchmentSquareKilometres);

    /// <summary>The rain-weighted catchment, in square kilometres, of a discharge on a lattice.</summary>
    internal static double CatchmentSquareKilometres(MapGrid grid, double discharge) => Rivers.Catchment(MapSteps.Of(grid), discharge);
}
