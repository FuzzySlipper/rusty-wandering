using System.Runtime.CompilerServices;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Registers Wandering's drawn-continent hooks onto general Layer 1 (<see cref="WorldMap"/> and
/// <see cref="MapSimulation"/>) when <c>Land/Designed/</c> is compiled into an assembly, so the
/// general land steps never reference drawn-continent types directly.
/// </summary>
internal static class DesignedContinentHooks
{
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Register()
    {
        MapSimulation.DefaultContinentRunner = static (configuration, recipe) =>
            ContinentDesign.For(configuration.Size) is ContinentDesign design
                ? MapSimulation.Run(configuration, recipe, design)
                : null;

        WorldMap.DefaultNamedLakes = static size =>
            ContinentDesign.For(size) is ContinentDesign design ? MapLakes.NamedFrom(design) : null;

        WorldMap.DefaultSiteExclusion = static size =>
            ContinentDesign.For(size) is ContinentDesign design ? design.BeyondFrontier : null;
    }
}
