using System.Runtime.CompilerServices;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Wires Layer 3's underground karst sink-seating rule onto <see cref="MapDrainage.DefaultSinkSeatable"/>
/// so Layer 2 <see cref="MapDrainage"/> never depends on Layer 3 <see cref="UndergroundPlan"/>.
/// </summary>
internal static class WalkedDrainageHooks
{
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Register()
    {
        MapDrainage.DefaultSinkSeatable = UndergroundPlan.SinkSeatable;
    }
}
