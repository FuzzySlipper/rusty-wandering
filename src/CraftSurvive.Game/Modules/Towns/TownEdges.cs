using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// A retaining edge's piece (#11402): a kit piece standing on a step between two of a town's blocks, at the upper block's
/// <see cref="Level"/>, in the town's ground frame (<see cref="TownGround.Local"/>, never mirrored). <see cref="Yaw"/> turns the
/// piece's +X toward the lower block; its length runs along its own Z.
/// </summary>
internal readonly record struct TownEdgePiece(string Piece, double Along, double Across, float Yaw, double Level);

/// <summary>
/// The retaining edges between a town's blocks (#11402; design: den-wiki "Towns and fellow explorers", Town blocks). Where
/// two neighbouring blocks stand a metre apart, a stone wall runs the step's length, broken at the street join in its middle (the
/// sockets, tiles 7 and 8 of every block's side) by steps down from the upper block. Until a town's plan says each block's edges
/// (#11403), every step between two blocks is a street join; an open edge's bank comes with the plans.
/// </summary>
internal static class TownEdges
{
    internal const string Wall = "terrace-wall", Steps = "terrace-steps";

    /// <summary>A wall piece's length (m): a block's side less its street join, either side of it.</summary>
    internal const double WallMetres = 14;

    /// <summary>The steps' width (m): the street join, two 2 m tiles.</summary>
    internal const double StepsMetres = 4;

    /// <summary>The pieces along a step, by where each centre stands along it (m from its start).</summary>
    private static readonly (string Piece, double At)[] Run =
        [(Wall, WallMetres / 2), (Steps, TownGround.BlockMetres / 2), (Wall, TownGround.BlockMetres - (WallMetres / 2))];

    /// <summary>Every piece on every step of a town's grid.</summary>
    internal static IEnumerable<TownEdgePiece> For(TownGround ground)
    {
        foreach (TownStep step in ground.Steps())
        {
            // A step between two columns runs across the frame, the lower block on the water's side when the first is higher;
            // a step between two rows runs along it, the lower block on the far side across.
            float yaw = step.Along ? (step.HighFirst ? 270 : 90) : (step.HighFirst ? 0 : 180);
            double length = Math.Sqrt(Square(step.ToAlong - step.FromAlong) + Square(step.ToAcross - step.FromAcross));
            foreach ((string piece, double at) in Run)
            {
                double t = at / length;
                yield return new(piece, step.FromAlong + ((step.ToAlong - step.FromAlong) * t), step.FromAcross + ((step.ToAcross - step.FromAcross) * t),
                    yaw, step.High);
            }
        }
    }

    private static double Square(double value) => value * value;
}
