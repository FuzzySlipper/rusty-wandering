using System.Runtime.CompilerServices;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Wires Layer 3's seams into Layer 2:
/// <see cref="MapDrainage.DefaultSinkSeatable"/> (<see cref="UndergroundPlan.SinkSeatable"/>) and
/// <see cref="Settlements.DefaultPadOperations"/> (<see cref="TownGround.Levelled"/>,
/// <see cref="TownGround.MeasureWheelWater"/>, <see cref="TownGround.ApronStep"/>) so Layer 2
/// never depends on Layer 3 walked placement or underground code.
/// </summary>
internal static class WalkedDrainageHooks
{
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Register()
    {
        MapDrainage.DefaultSinkSeatable = UndergroundPlan.SinkSeatable;
        Settlements.DefaultPadOperations = new(
            TownGround.Levelled,
            TownGround.MeasureWheelWater,
            static (ground, natural) => ground.ApronStep(natural));
    }
}
