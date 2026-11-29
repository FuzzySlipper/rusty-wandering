using System.Runtime.CompilerServices;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Where an ancient tower peak's crown stands (#11255): the summit the generator made for the design's tower peak, in world
/// metres, and the continent's ground there. The crown is the buried tower's exposed top; its interior is #11254's.
/// </summary>
/// <param name="Index">The tower's place among the design's tower peaks: stable while the design is.</param>
/// <param name="BaseRadiusMetres">How far the peak's uplift reaches from its summit.</param>
internal sealed record AncientTowerCrown(int Index, string Name, double X, double Z, double Elevation, double BaseRadiusMetres);

/// <summary>The ancient tower peaks' crowns on a continent (#11255), found once per map.</summary>
internal static class AncientTowers
{
    /// <summary>A crown is the highest continent node within this share of its peak's radius of the designed point.</summary>
    internal const double CrownSearchShare = 0.25;

    private static readonly ConditionalWeakTable<WorldMap, IReadOnlyList<AncientTowerCrown>> Found = [];

    /// <summary>The crowns of the design's tower peaks, in design order; none on a world without a design.</summary>
    internal static IReadOnlyList<AncientTowerCrown> Crowns(WorldMap map) => Found.GetValue(map, static m => Find(m, ContinentDesign.For(m.Configuration.Size)));

    internal static IReadOnlyList<AncientTowerCrown> Find(WorldMap map, ContinentDesign? design)
    {
        if (design is null || map.RegionFrame is not null) return [];
        MapGrid grid = map.Grid;
        List<AncientTowerCrown> crowns = [];
        int index = 0;
        foreach (DesignPeak peak in design.AncientTowers)
        {
            double x = peak.At[0] * grid.Radius, z = peak.At[1] * grid.Radius, reach = peak.Radius * CrownSearchShare * grid.Radius;
            int best = grid.Nearest(x, z);
            for (int i = 0; i < grid.Count; i++)
            {
                double dx = grid.X(i) - x, dz = grid.Z(i) - z;
                if ((dx * dx) + (dz * dz) <= reach * reach && map.Fields.Elevation[i] > map.Fields.Elevation[best]) best = i;
            }

            crowns.Add(new(index++, peak.Name, grid.X(best), grid.Z(best), map.Fields.Elevation[best], peak.Radius * grid.Radius));
        }

        return crowns;
    }
}
