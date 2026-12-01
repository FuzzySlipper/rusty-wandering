namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Where a canyon's monumental entrance stands (#11249; Patch, 2026-12-01, board den-01M8PCPYTWBTGPV177H22VAQXH: "C both"):
/// a large Ancient opening built into the canyon's wall, in front of a cave system. Every ruin canyon (a buried city cut
/// open, #11248) has one, at its deepest; a natural canyon cut deep into limestone has one in each stretch of its length,
/// at that stretch's deepest. The cave system whose cliff mouth comes out nearest a gate point takes it
/// (<see cref="UndergroundPlanner"/>).
/// </summary>
internal sealed record CanyonGate(int Canyon, CanyonSource Source, double X, double Z, double Depth, double Floor = 0);

internal static class CanyonGates
{
    /// <summary>The least depth of a natural canyon's wall that can hold a gate: only the deepest canyons have one.</summary>
    internal const double LeastNaturalDepthMetres = 150;

    /// <summary>A natural canyon has at most one gate in each stretch this long.</summary>
    internal const double NaturalStretchMetres = 20_000;

    /// <summary>How far from a gate point a cliff mouth may come out and still take it.</summary>
    internal const double ReachMetres = 1_500;

    /// <summary>
    /// How far a ruin canyon's gate reaches for a cave system with no cliff mouth on its wall (Patch, 2026-12-01: "3 both"): a
    /// passage of the opening's size is cut from the wall to the nearest box this near.
    /// </summary>
    internal const double PassageReachMetres = 500;

    /// <summary>Every canyon's gate points, ruin canyons first, in canyon order.</summary>
    internal static IReadOnlyList<CanyonGate> Of(MapCanyons canyons)
    {
        List<CanyonGate> gates = [];
        for (int c = 0; c < canyons.Canyons.Count; c++)
        {
            Canyon canyon = canyons.Canyons[c];
            if (canyon.Points.Length == 0) continue;
            if (canyon.Source == CanyonSource.Ruin)
            {
                CanyonPoint deepest = canyon.Points.MaxBy(p => p.Depth);
                if (deepest.Depth > 0) gates.Add(new CanyonGate(c, canyon.Source, deepest.X, deepest.Z, deepest.Depth, deepest.Floor));
                continue;
            }

            // A natural canyon: the deepest limestone point of each stretch, where the wall is deep enough.
            double along = 0, stretchEnd = NaturalStretchMetres;
            CanyonPoint? best = null;
            for (int i = 0; i < canyon.Points.Length; i++)
            {
                CanyonPoint p = canyon.Points[i];
                if (i > 0) along += Math.Sqrt(Square(p.X - canyon.Points[i - 1].X) + Square(p.Z - canyon.Points[i - 1].Z));
                if (along > stretchEnd)
                {
                    if (best is CanyonPoint chosen) gates.Add(new CanyonGate(c, canyon.Source, chosen.X, chosen.Z, chosen.Depth, chosen.Floor));
                    best = null;
                    stretchEnd += NaturalStretchMetres;
                }

                if (p.Rock == RockKind.Limestone && p.Depth >= LeastNaturalDepthMetres && (best is not CanyonPoint known || p.Depth > known.Depth)) best = p;
            }

            if (best is CanyonPoint last) gates.Add(new CanyonGate(c, canyon.Source, last.X, last.Z, last.Depth, last.Floor));
        }

        return gates;
    }

    private static double Square(double v) => v * v;
}
