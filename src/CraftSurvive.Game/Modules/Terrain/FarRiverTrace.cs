using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// A river's course on the far field's lattice (#11387). The far field draws water at a vertex whose sample lies in
/// the water, and its cells are eight metres: a river a few cells wide or less meets the lattice only here and there,
/// where its deepest water happens to cross a vertex, and drew as a row of separate squares. Its shaped centreline is
/// traced across the lattice instead: the vertex nearest each point along it, with a vertex added at every diagonal step,
/// so the cells the vertices own join edge to edge as one stream. Each vertex follows from the world lattice and the
/// centreline alone, so neighbouring tiles trace the same vertices where they meet. Engine-free.
/// </summary>
internal static class FarRiverTrace
{
    /// <summary>The traced points along a centreline, in far cells: at most a quarter of a cell apart.</summary>
    private const double PointsPerCell = 4;

    /// <summary>A traced vertex: its lattice column and row, and the world point on the centreline that reached it.</summary>
    internal readonly record struct Vertex(int I, int J, double X, double Z);

    /// <summary>
    /// The lattice vertices a centreline crosses, in order along it, each once per visit: the lattice's vertex (0, 0) stands
    /// at (<paramref name="originX"/>, <paramref name="originZ"/>), <paramref name="cell"/> metres apart; only vertices
    /// from <paramref name="first"/> to <paramref name="last"/> along both axes are given.
    /// </summary>
    internal static IEnumerable<Vertex> Trace(IReadOnlyList<RiverPoint> points, double originX, double originZ, double cell, int first, int last)
    {
        if (points.Count < 2) yield break;
        (int I, int J)? previous = null;
        for (int s = 0; s + 1 < points.Count; s++)
        {
            RiverPoint a = points[s], b = points[s + 1];
            double length = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Z - a.Z) * (b.Z - a.Z)));
            int pieces = Math.Max(1, (int)Math.Ceiling(length * PointsPerCell / cell));
            for (int p = s == 0 ? 0 : 1; p <= pieces; p++)
            {
                double t = p / (double)pieces, x = a.X + ((b.X - a.X) * t), z = a.Z + ((b.Z - a.Z) * t);
                int i = Nearest(x, originX, cell), j = Nearest(z, originZ, cell);
                if (previous is (int pi, int pj))
                {
                    if (pi == i && pj == j) continue;
                    if (pi != i && pj != j)
                    {
                        // A diagonal step: the corner vertex nearer the point joins the two, so their cells share an edge.
                        double viaColumn = Distance(i, pj), viaRow = Distance(pi, j);
                        (int ci, int cj) = viaColumn <= viaRow ? (i, pj) : (pi, j);
                        if (Inside(ci, cj, first, last)) yield return new(ci, cj, x, z);
                    }
                }

                previous = (i, j);
                if (Inside(i, j, first, last)) yield return new(i, j, x, z);

                double Distance(int vi, int vj)
                {
                    double dx = originX + (vi * cell) - x, dz = originZ + (vj * cell) - z;
                    return (dx * dx) + (dz * dz);
                }
            }
        }
    }

    /// <summary>The lattice index nearest a coordinate: halves round up, the same in every tile.</summary>
    private static int Nearest(double v, double origin, double cell) => (int)Math.Floor(((v - origin) / cell) + 0.5);

    private static bool Inside(int i, int j, int first, int last) => i >= first && i <= last && j >= first && j <= last;
}
