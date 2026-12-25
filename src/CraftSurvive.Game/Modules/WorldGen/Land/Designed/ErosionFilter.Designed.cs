namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>Drawn-continent pass-shelter constructor for <see cref="ErodedHeights"/>.</summary>
internal sealed partial class ErodedHeights
{
    internal ErodedHeights(WorldMap map, ErosionFilter filter, ContinentDesign? design)
        : this(map, filter, design is { Passes.Count: > 0 } ? (u, v) => design.PassReach(u, v) : null)
    {
    }
}
