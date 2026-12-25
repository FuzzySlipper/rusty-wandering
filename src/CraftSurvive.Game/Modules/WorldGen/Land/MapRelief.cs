namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Land that erosion wears down: heights, uplift, rock, sea and where water leaves it. Only the walked drainage and the region tiles
/// still use this and <see cref="MapErosion"/>. The map itself is made with Rusty Worlds' steps (<see cref="MapSimulation"/>).
/// </summary>
internal sealed class MapRelief
{
    private MapRelief(MapGrid grid)
    {
        Grid = grid;
        Height = new double[grid.Count];
        Uplift = new double[grid.Count];
        Hardness = new double[grid.Count];
        Sea = new bool[grid.Count];
        Outlet = new bool[grid.Count];
    }

    internal MapGrid Grid { get; }
    /// <summary>Initial surface in simulation units; erosion rescales it to metres afterwards.</summary>
    internal double[] Height { get; }
    internal double[] Uplift { get; }
    /// <summary>0..1 rock resistance: high values erode slowly and stand as ridges and mesas.</summary>
    internal double[] Hardness { get; }
    internal bool[] Sea { get; }
    /// <summary>Base level: open sea, plus the border where a side meets the sea.</summary>
    internal bool[] Outlet { get; }
    /// <summary>
    /// A relief from given heights in metres, for a region tile's local erosion (#9550): no uplift, the
    /// given rock resistance, and the given sea and base-level nodes.
    /// </summary>
    internal static MapRelief FromHeights(MapGrid grid, double[] height, double[] hardness, bool[] sea, bool[] outlet)
    {
        MapRelief relief = new(grid);
        Array.Copy(height, relief.Height, height.Length);
        Array.Copy(hardness, relief.Hardness, hardness.Length);
        Array.Copy(sea, relief.Sea, sea.Length);
        Array.Copy(outlet, relief.Outlet, outlet.Length);
        return relief;
    }
}
