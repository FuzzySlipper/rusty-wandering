using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The continent's trails (#11454; Patch 2026-12-06, board post den-01M95BSCJBWGKR0X0JCNS91APP), laid by Rusty Worlds between its ports,
/// towns and villages (<see cref="SettledLand.Lay"/>). What this game says of them: what its design makes each step cost, which country
/// they keep out of, that ports and towns have the bridges, and that a canyon is hard to get through.
/// </summary>
internal static class TrailRules
{
    internal const ulong PathSalt = 0x7A11_5E3D_11454UL;

    /// <summary>How a trail looks to somebody on it (m): as wide as its routes make it, and wandering a little.</summary>
    internal static TrailPathSettings Path { get; } = new()
    {
        HalfWidth = 1, HalfWidthPerRoute = 0.25, Widest = 2, Ragged = 0.25, Smoothings = 3, Strays = 10, StraysOver = 180, Straight = 120,
    };

    internal static TrailSettings Of(DesignTrails design) => new()
    {
        DoubleAt = design.GradeScale, Steepest = design.SteepestGrade, AboveSea = 0.5,
        StreamFrom = design.StreamLeastFlow, Stream = design.StreamMetres, Ford = design.FordMetres, Wade = design.WadeMetres,
        Bridge = design.BridgeMetres, BridgeReach = design.BridgeReachMetres, Trodden = design.TrodShare, BesidePlace = 6,
    };

    internal static TrailPlace Place(Settlement settlement) => new(settlement.Key, settlement.X, settlement.Z);

    /// <summary>Whether a canyon at least as deep as the design's least cuts at a point.</summary>
    internal static bool InCanyon(MapDrainage drainage, DesignTrails design, double x, double z) =>
        drainage.Canyons.Any && drainage.Canyons.At(x, z) is CanyonInfluence cut && cut.Depth >= design.CanyonLeastDepthMetres;

    internal static TrailRouter Router(WorldMap continent, MapDrainage drainage, DesignTrails design, IEnumerable<Settlement> bridgeTowns, Func<double, double, bool> playable)
    {
        MapGrid grid = drainage.Grid;
        TrailSettings settings = Of(design);
        return new(TrailGround.Of(drainage.Network, settings, [.. bridgeTowns.Select(town => (town.X, town.Z))],
            closed: i => !playable(grid.X(i), grid.Z(i)),
            harder: i => InCanyon(drainage, design, grid.X(i), grid.Z(i)) ? design.CanyonMetres : 0), settings);
    }
}
