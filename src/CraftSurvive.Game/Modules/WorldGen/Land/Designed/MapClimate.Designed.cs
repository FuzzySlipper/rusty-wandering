namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>Drawn-continent constructor for <see cref="MapClimate"/> in <c>Land/Designed/</c>.</summary>
internal sealed partial class MapClimate
{
    internal MapClimate(ulong seed, MapScale scale, DesignClimate? design)
        : this(seed, scale,
            design is { } c ? DesignClimate.Angle(c.ColdToward) : null,
            design is { } c2 ? DesignClimate.Angle(c2.WindToward) : null,
            absolute: design is not null)
    {
    }
}
