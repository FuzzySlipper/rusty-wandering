using System.Runtime.CompilerServices;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Wires Layer 2's town-clearance delegate onto <see cref="MapDrainage.DefaultTownClearance"/> so
/// <see cref="MapDrainage"/> does not directly reference <see cref="Settlements"/> while keeping
/// bit-for-bit identical ruin-canyon placement.
/// </summary>
internal static class MacroDrainageHooks
{
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Register()
    {
        MapDrainage.DefaultTownClearance = static (continent, design, drainage) =>
            [.. Settlements.Choose(continent, design, drainage).Select(town => (town.X, town.Z))];
    }
}
