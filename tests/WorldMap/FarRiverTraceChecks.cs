using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// A river traced on the far field's lattice (#11387): its vertices join edge to edge along any course, lie by the
/// centreline, and are the same vertices whichever tile traces them.
/// </summary>
internal static class FarRiverTraceChecks
{
    private const double Cell = FarGround.CellMetres;

    internal static void Run()
    {
        foreach ((string name, RiverPoint[] course) in Courses())
        {
            FarRiverTrace.Vertex[] all = [.. FarRiverTrace.Trace(course, 0, 0, Cell, int.MinValue, int.MaxValue)];
            Check.That(all.Length > 4, $"a {name} course is traced ({all.Length} vertices)");
            bool joined = true, near = true;
            for (int v = 1; v < all.Length; v++)
                joined &= Math.Abs(all[v].I - all[v - 1].I) + Math.Abs(all[v].J - all[v - 1].J) == 1;
            foreach (FarRiverTrace.Vertex vertex in all)
                near &= Distance(course, vertex.I * Cell, vertex.J * Cell) <= Cell * 0.75;
            Check.That(joined, $"each vertex of a {name} course shares an edge with the last, so its cells draw one stream");
            Check.That(near, $"every vertex of a {name} course lies within three quarters of a cell of the centreline");

            // A tile three cells in and five along traces the same vertices where it reaches.
            const int OffsetI = 3, OffsetJ = -5, First = -2, Last = 18;
            HashSet<(int, int)> whole = [.. all.Select(v => (v.I, v.J))];
            HashSet<(int, int)> tile = [.. FarRiverTrace.Trace(course, OffsetI * Cell, OffsetJ * Cell, Cell, First, Last).Select(v => (v.I + OffsetI, v.J + OffsetJ))];
            HashSet<(int, int)> expected = [.. whole.Where(v => v.Item1 - OffsetI >= First && v.Item1 - OffsetI <= Last && v.Item2 - OffsetJ >= First && v.Item2 - OffsetJ <= Last)];
            Check.That(tile.SetEquals(expected), $"a tile traces a {name} course's vertices as the whole lattice does ({tile.Count} of {expected.Count})");
        }
    }

    private static IEnumerable<(string, RiverPoint[])> Courses()
    {
        yield return ("diagonal", [new(1, 2, 0, 2, 1), new(150, 140, 0, 2, 1)]);
        yield return ("shallow", [new(-3, 7, 0, 2, 1), new(160, 31, 0, 2, 1)]);
        yield return ("meandering", [.. Enumerable.Range(0, 60).Select(k => new RiverPoint(k * 2.7, 20 + (14 * Math.Sin(k * 0.21)), 0, 2, 1))]);
    }

    private static double Distance(RiverPoint[] course, double x, double z)
    {
        double best = double.MaxValue;
        for (int s = 0; s + 1 < course.Length; s++)
        {
            RiverPoint a = course[s], b = course[s + 1];
            double dx = b.X - a.X, dz = b.Z - a.Z, t = Math.Clamp((((x - a.X) * dx) + ((z - a.Z) * dz)) / ((dx * dx) + (dz * dz)), 0, 1);
            double ex = a.X + (dx * t) - x, ez = a.Z + (dz * t) - z;
            best = Math.Min(best, Math.Sqrt((ex * ex) + (ez * ez)));
        }

        return best;
    }
}
