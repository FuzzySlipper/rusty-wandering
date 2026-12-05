using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// A kit piece as its town stands it in the world (#11402): its origin (world metres) and turn. <see cref="Layout"/> is the layout's
/// piece it stands for, none for the landmark and the retaining edges.
/// </summary>
internal sealed record StoodPiece(KitPiece Kit, LayoutPiece? Layout, (double X, double Y, double Z) Origin, Quaternion Turn)
{
    /// <summary>A point of the piece's own frame in the world.</summary>
    internal (double X, double Y, double Z) At(Vector3 local)
    {
        Vector3 turned = Vector3.Transform(local, Turn);
        return (Origin.X + turned.X, Origin.Y + turned.Y, Origin.Z + turned.Z);
    }
}

/// <summary>
/// Where a town's pieces stand on its blocks (#11402): each on the level of the block under its origin, drawn where the walked
/// ground draws that level, and its doors, keepers, lamps and signs where the piece puts them. No Engine state: the presence draws
/// what this stands, and the lanes check that what it stands is on its ground.
/// </summary>
internal static class TownStanding
{
    /// <summary>
    /// How far the drawn ground stands over a block's level (m): read in the middle of the seat's waterfront block, where the pad holds
    /// the ground to the block's level whichever point of a terrain column <paramref name="groundAt"/> samples (R11402-3). Read at
    /// the seat itself, a sample a column off on the other side of a step would draw the whole town a metre off.
    /// </summary>
    internal static double Drawn(TownGround ground, Func<double, double, double> groundAt)
    {
        TownGrid grid = ground.Grid;
        int row = Math.Clamp((int)Math.Floor(-grid.AcrossMin / TownGround.BlockMetres), 0, grid.Rows - 1);
        (double x, double z) = ground.World(TownGround.Waterfront - (TownGround.BlockMetres / 2), grid.AcrossMin + ((row + .5) * TownGround.BlockMetres));
        return groundAt(x, z) - grid.Level(grid.Columns - 1, row);
    }

    /// <summary>The layout's pieces as the town stands them, then its landmark, each on the level of the block under it.</summary>
    internal static IReadOnlyList<StoodPiece> Pieces(TownSite site, IReadOnlyDictionary<string, KitPiece> kit, double drawn)
    {
        TownFrame at = site.Frame;
        TownGround ground = site.Settlement.Ground;
        List<StoodPiece> pieces = [];
        foreach (LayoutPiece piece in site.Pieces)
            pieces.Add(new(kit[piece.Piece], piece, World(piece.At), piece.Pier ? at.TurnAlong(piece.Yaw) : at.Turn(piece.Yaw)));
        pieces.Add(new(kit[site.Landmark], null, World(site.Layout.Landmark.At), at.Turn(site.Layout.Landmark.Yaw)));
        return pieces;

        (double X, double Y, double Z) World(Vector3 local)
        {
            (double x, double y, double z) = at.World(local);
            return (x, ground.NearestLevel(x, z) + drawn + y - at.Y, z);
        }
    }

    /// <summary>
    /// The retaining edges between blocks at different levels, in the ground's own frame: a mirrored layout does not mirror its grid.
    /// </summary>
    internal static IReadOnlyList<StoodPiece> Edges(TownSite site, IReadOnlyDictionary<string, KitPiece> kit, double drawn)
    {
        TownGround ground = site.Settlement.Ground;
        TownFrame plain = site.Frame with { Mirrored = false };
        List<StoodPiece> edges = [];
        foreach (TownEdgePiece edge in TownEdges.For(ground))
        {
            (double x, double z) = ground.World(edge.Along, edge.Across);
            edges.Add(new(kit[edge.Piece], null, (x, edge.Level + drawn, z), plain.Turn(edge.Yaw)));
        }

        return edges;
    }

    /// <summary>How far (m) a door or a keeper may stand off the ground under it.</summary>
    internal const double OnGroundMetres = .05;

    /// <summary>The most the ground may rise or fall (m) a metre from the arrival point: a slope a traveller stands and walks on.</summary>
    internal const double ArrivalRiseMetres = .5;

    /// <summary>
    /// What a town stands off its ground (#11402, R11402-2), none when sound: a service's door or keeper not on the ground under it,
    /// a building across a step between two blocks, an arrival point too steep to stand on or under water.
    /// </summary>
    internal static IReadOnlyList<string> Problems(TownSite site, IReadOnlyDictionary<string, KitPiece> kit, Func<double, double, double> groundAt,
        Func<double, double, double>? depthAt = null)
    {
        List<string> problems = [];
        TownGround ground = site.Settlement.Ground;
        double drawn = Drawn(ground, groundAt);
        foreach (StoodPiece piece in Pieces(site, kit, drawn))
        {
            string name = piece.Kit.Key;
            if (piece.Kit.Kind == "building")
            {
                double level = piece.Origin.Y - drawn;
                foreach (Vector3 corner in new[] { piece.Kit.Min, piece.Kit.Max, new(piece.Kit.Min.X, 0, piece.Kit.Max.Z), new(piece.Kit.Max.X, 0, piece.Kit.Min.Z) })
                {
                    (double x, _, double z) = piece.At(corner with { Y = 0 });
                    if (Math.Abs(ground.NearestLevel(x, z) - level) > OnGroundMetres) Problem($"{name} stands across a step: a corner on {ground.NearestLevel(x, z):F0} m, its floor on {level:F0} m");
                }
            }

            if (piece.Layout?.Service is not string service) continue;
            if (piece.Kit.Entrance is Vector3 entrance) OnGround($"{service}'s door", piece.At(entrance with { Y = 0 }));
            if (piece.Kit.Keeper is Vector3 keeper) OnGround($"{service}'s keeper", piece.At(keeper));
        }

        (double ax, double az) = site.Arrival;
        double here = groundAt(ax, az);
        double rise = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }.Max(d => Math.Abs(groundAt(ax + d.Item1, az + d.Item2) - here));
        if (rise > ArrivalRiseMetres) Problem($"the arrival point is too steep to stand on: {rise:F2} m in a metre");
        if (depthAt is not null && depthAt(ax, az) > 0) Problem($"the arrival point is under {depthAt(ax, az):F2} m of water");
        return problems;

        void OnGround(string what, (double X, double Y, double Z) at)
        {
            double under = groundAt(at.X, at.Z);
            if (Math.Abs(at.Y - under) > OnGroundMetres) Problem($"{what} stands {at.Y - under:+0.00;-0.00} m off the ground at {at.X:F1},{at.Z:F1}");
        }

        void Problem(string text) => problems.Add(string.Create(CultureInfo.InvariantCulture, $"{site.Name}: {text}"));
    }
}
