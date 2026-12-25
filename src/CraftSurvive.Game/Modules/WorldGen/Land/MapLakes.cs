using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// What a lake is: a long valley drowned behind a rock sill, a round basin that fills and spills, a closed
/// dry basin holding a salt lake or a playa, or the design's own. The first four are Rusty Worlds', in its order.
/// </summary>
internal enum LakeKind { Valley, Basin, Salt, Playa, Designed }

/// <summary>
/// A lake on the map lattice (#9876): the nodes under its surface, its level, the spill level its basin
/// holds to, whether it is closed (evaporation takes its inflow before it fills), where it spills, and
/// how its area grows with its level (for routing a lake as storage, #9878).
/// </summary>
internal sealed record Lake(
    int Id,
    LakeKind Kind,
    string Name,
    int[] Nodes,
    int[] Basin,
    double Level,
    double Spill,
    bool Closed,
    int Outlet,
    double AreaSquareKilometres,
    double MaximumDepth,
    double InflowFlow,
    double EvaporationMetres,
    (double Level, double AreaSquareKilometres)[] LevelArea);

/// <summary>Plain description of a named caller-asked lake area in map units (-1..1) for classifying found lakes.</summary>
internal readonly record struct NamedLakeArea(string Name, double U, double V, double Radius);

/// <summary>
/// The map's lakes under the game's names (#9876). Erosion fills every depression as it works, so the land it leaves holds no lake.
/// Lakes are dug after it (<see cref="MapSimulation"/>): valleys drowned behind a sill of hard rock, closed basins in dry country and
/// those a design asks for. Only the hollow is saved, in the elevation. Rusty Worlds finds the rest again from the saved fields whenever
/// a map is built: a basin stands full and its river runs on, or at the level where its inflow balances evaporation (a salt lake; a
/// playa if that leaves little of the basin wet).
/// </summary>
internal static class MapLakes
{
    /// <summary>The lakes that a map's fields hold, those a design asked for with its names for them. A lake is a design's if its lowest node lies there.</summary>
    internal static IReadOnlyList<Lake> Named(LandMap land, IReadOnlyList<NamedLakeArea> areas)
    {
        LandGrid grid = land.Fields.Grid;
        return [.. land.Lakes.Select(lake =>
        {
            int lowest = lake.Basin.MinBy(node => land.Fields.Elevation[node]);
            double u = grid.X(lowest) / grid.Radius, v = grid.Z(lowest) / grid.Radius;
            string? name = areas.Where(area => Math.Sqrt(Math.Pow(u - area.U, 2) + Math.Pow(v - area.V, 2)) <= area.Radius).Select(area => area.Name).FirstOrDefault();
            return new Lake(lake.Id, name is null ? (LakeKind)lake.Kind : LakeKind.Designed, name ?? "", lake.Nodes, lake.Basin, lake.Level, lake.Spill, lake.Closed,
                lake.Outlet, lake.Area, lake.Depth, lake.Inflow, lake.DryingUp, lake.AreaAtLevel);
        })];
    }

    /// <summary>The lakes a design asks for, which keep its names for them.</summary>
    internal static NamedLakeArea[] NamedFrom(ContinentDesign? design) =>
        design is null ? [] : [.. design.Lakes.Select(lake => new NamedLakeArea(lake.Name, lake.At[0], lake.At[1], lake.Radius))];

    /// <summary>The closed lakes' nodes, for checking two findings route alike.</summary>
    internal static HashSet<int> ClosedNodes(IReadOnlyList<Lake> lakes) => [.. lakes.Where(l => l.Closed).SelectMany(l => l.Nodes)];
}
