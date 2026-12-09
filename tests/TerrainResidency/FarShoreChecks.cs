using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Water;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// The far field's waterline (#11455): water and ice are layers weighed by the water's depth (<see cref="FarShore"/>), so
/// the shore is drawn where the shares cross a half. Over straight shores at many angles and bank slopes on the far
/// field's eight-metre lattice, that crossing, along every edge of either triangulation, must lie close to where the bank
/// really crosses the water. The old rule (each triangle all one material by majority) put it up to a whole cell off.
/// </summary>
internal static class FarShoreChecks
{
    private const double Cell = FarGround.CellMetres;
    private const int Side = 24;
    private const double Half = 0.5;

    /// <summary>How far the drawn waterline may lie from the true one (metres), on every bank from a floodplain's to a cliff's foot.</summary>
    private const double Tolerance = 0.75;

    internal static void Run()
    {
        foreach (FarLayerSet set in Enum.GetValues<FarLayerSet>())
        {
            string[] layers = FarGroundBlend.Layers(set);
            Check.That(layers.Length == FarGroundBlend.IceLayer + 1 && layers[FarGroundBlend.IceLayer] == FarShore.IceMap,
                $"the {set} set carries ice as its fifth and last layer (liquid water is the water channel's, #11496)");
        }

        double worstNew = 0, worstOld = 0;
        Dictionary<double, double> bySlope = [];
        foreach (double slope in (double[])[0.02, 0.05, 0.12, 0.3, 0.8])
        for (int degrees = 0; degrees < 180; degrees += 7)
        for (double offset = 0.13; offset < Cell; offset += 2.9)
        {
            double angle = degrees * Math.PI / 180, nx = Math.Cos(angle), nz = Math.Sin(angle);
            double centre = (Side / 2 * Cell) + offset;
            // Ground rises away from the water across the line n.p = centre; the water stands at nought.
            double Ground(int i, int j) => slope * ((nx * i * Cell) + (nz * j * Cell) - centre);
            FarShore.Point?[,] points = new FarShore.Point?[Side, Side];
            for (int j = 0; j < Side; j++)
            for (int i = 0; i < Side; i++)
            {
                double ground = Ground(i, j);
                points[i, j] = new FarShore.Point(ground, 0, ground < 0, false, false);
            }

            float[,] shares = new float[Side, Side];
            for (int j = 1; j < Side - 1; j++)
            for (int i = 1; i < Side - 1; i++)
            {
                int vi = i, vj = j;
                shares[i, j] = FarShore.At((dx, dz) => points[vi + dx, vj + dz], Cell).Water;
            }

            double worst = WorstCrossing(shares, nx, nz, centre);
            bySlope[slope] = Math.Max(bySlope.GetValueOrDefault(slope), worst);
            worstNew = Math.Max(worstNew, worst);
            worstOld = Math.Max(worstOld, WorstMajorityEdge(points, nx, nz, centre));
        }

        Console.WriteLine("far shore: worst drawn waterline off the true one by bank slope: "
            + string.Join(", ", bySlope.Select(pair => $"{pair.Key} m/m {pair.Value:F2} m")) + $"; old rule {worstOld:F2} m");
        Check.That(worstNew <= Tolerance, $"the drawn waterline lies within {Tolerance} m of the true one at every slope (worst {worstNew:F2} m)");
        Check.That(worstOld >= Cell / 2,
            $"the old majority rule's shore strays at least half a cell (worst {worstOld:F2} m), which is what this replaces");

        // Open water is all water, open land none, and the share never sits on the half at a vertex.
        FarShore.Point wet = new(-3, 0, true, false, false), dry = new(3, 0, false, false, false);
        Check.That(FarShore.At((_, _) => wet, Cell).Water == 1f, "water with no dry neighbour weighs only water");
        Check.That(FarShore.At((_, _) => dry, Cell).Water == 0f, "land with no wet neighbour weighs no water");
        FarShore.Point level = new(0, 0, false, false, false);
        Check.That(FarShore.At((dx, dz) => dx == 0 && dz == 0 ? level : wet, Cell).Water < Half,
            "a dry vertex at the water's own height still weighs less than half");
        FarShore.Point low = new(-0.5, 0, false, false, false);
        Check.That(FarShore.At((dx, dz) => dx == 0 && dz == 0 ? low : wet, Cell).Water < Half,
            "a dry vertex under the water's top (a dry bed's lip) still weighs less than half");

        // Frozen water weighs as ice, on the water and on the bank beside it.
        FarShore.Point ice = new(-1, 0, true, false, true);
        Check.That(FarShore.At((dx, dz) => dx == 0 && dz == 0 ? ice : dry, Cell) is { Water: > 0.5f, Ice: true }, "a frozen shore vertex weighs ice");
        Check.That(FarShore.At((dx, dz) => dx == 0 && dz == 0 ? dry : ice, Cell) is { Water: < 0.5f, Ice: true }, "a bank vertex beside ice weighs ice");

        WaterChannel();

        // A traced river (#11387) draws below its ground: its line weighs over half, so its water runs on along the line, and the
        // banks a cell away none.
        FarShore.Point traced = new(4, 1, true, true, false), bank = new(6, 0, false, false, false);
        float line = FarShore.At((dx, dz) => dz == 0 ? traced : bank, Cell).Water;
        float beside = FarShore.At((dx, dz) => dz == 1 ? traced : bank, Cell).Water;
        Check.That(line > Half && beside == 0f, $"a traced river's line weighs {line:F2} and the bank beside it {beside:F2}");
    }

    /// <summary>
    /// The far water channel (#11496): a wet vertex keeps its level, a dry one beside liquid water takes it but never over its
    /// own ground, and none is given inside the near water's square or to ice. Over straight shores at every angle and bank
    /// slope, every lattice edge the true shore crosses has a level at both ends (so the Engine draws that cell), and where
    /// the water less the ground crosses nought along it (the Engine's per-pixel cut) is the true line.
    /// </summary>
    private static void WaterChannel()
    {
        const double level = 10, top = 10;
        Check.That(FarWater.Level(true, top, false, 7, double.NegativeInfinity) == top, "a wet vertex's water stands at its own level");
        Check.That(FarWater.Level(false, double.NegativeInfinity, false, 12, level) == level, "a dry bank over the water takes its neighbour's level");
        Check.That(FarWater.Level(false, double.NegativeInfinity, false, 9.5, level) < 9.5,
            "a dry lip lower than the water takes no sheet over its own ground");
        Check.That(FarWater.Level(false, double.NegativeInfinity, true, 12, level) is null, "the near water's square and ice take no level");
        Check.That(FarWater.Level(false, double.NegativeInfinity, false, 12, double.NegativeInfinity) is null, "land with no liquid water beside it takes none");
        Check.That(FarWater.Data(1, -2, new WaveExposure(100_000, 1, 1)) == new System.Numerics.Vector4(1, -2, 100, 1),
            "the far shader reads the current, the fetch in kilometres and the swell");

        double worst = 0;
        int uncovered = 0, crossings = 0;
        foreach (double slope in (double[])[0.02, 0.05, 0.12, 0.3, 0.8])
        for (int degrees = 0; degrees < 180; degrees += 7)
        for (double offset = 0.13; offset < Cell; offset += 2.9)
        {
            double angle = degrees * Math.PI / 180, nx = Math.Cos(angle), nz = Math.Sin(angle);
            double centre = (Side / 2 * Cell) + offset;
            double Ground(int i, int j) => slope * ((nx * i * Cell) + (nz * j * Cell) - centre);
            double?[,] levels = new double?[Side, Side];
            for (int j = 1; j < Side - 1; j++)
            for (int i = 1; i < Side - 1; i++)
            {
                double best = double.NegativeInfinity;
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                    if ((dx != 0 || dz != 0) && Ground(i + dx, j + dz) < 0) best = Math.Max(best, 0);
                levels[i, j] = FarWater.Level(Ground(i, j) < 0, 0, false, Ground(i, j), best);
            }

            for (int j = 1; j < Side - 2; j++)
            for (int i = 1; i < Side - 2; i++)
            foreach ((int di, int dj) in (ReadOnlySpan<(int, int)>)[(1, 0), (0, 1), (1, 1)])
            {
                double a = Ground(i, j), b = Ground(i + di, j + dj);
                if (a * b >= 0) continue;
                crossings++;
                if (levels[i, j] is not double la || levels[i + di, j + dj] is not double lb) { uncovered++; continue; }
                double da = la - a, db = lb - b;
                if (da * db >= 0) { uncovered++; continue; }
                double t = da / (da - db);
                worst = Math.Max(worst, Away(i + (t * di), j + (t * dj), nx, nz, centre));
            }
        }

        Console.WriteLine(FormattableString.Invariant($"far water: {crossings} shore crossings, {uncovered} undrawn, cut off the true line by at most {worst:F3} m"));
        Check.That(crossings > 0 && uncovered == 0, $"every edge the shore crosses draws water at both ends ({uncovered} of {crossings} do not)");
        Check.That(worst <= ChannelTolerance, $"the water channel's cut is the true shore (worst {worst:F3} m)");
    }

    /// <summary>How far the channel's cut may stray from the true shore (metres): on a straight bank it is exact but for rounding.</summary>
    private const double ChannelTolerance = 0.01;

    /// <summary>
    /// The farthest, over every lattice edge and both diagonals, that the point where the interpolated share crosses a half
    /// lies from the true shore.
    /// </summary>
    private static double WorstCrossing(float[,] shares, double nx, double nz, double centre)
    {
        double worst = 0;
        for (int j = 1; j < Side - 2; j++)
        for (int i = 1; i < Side - 2; i++)
        foreach ((int di, int dj) in (ReadOnlySpan<(int, int)>)[(1, 0), (0, 1), (1, 1)])
        {
            if (Crossing(shares[i, j], shares[i + di, j + dj]) is not double t) continue;
            worst = Math.Max(worst, Away(i + (t * di), j + (t * dj), nx, nz, centre));
        }

        for (int j = 1; j < Side - 2; j++)
        for (int i = 2; i < Side - 1; i++)
        {
            if (Crossing(shares[i, j], shares[i - 1, j + 1]) is not double t) continue;
            worst = Math.Max(worst, Away(i - t, j + t, nx, nz, centre));
        }

        return worst;
    }

    /// <summary>Where along an edge two shares cross a half, as a fraction from the first; null where they do not.</summary>
    private static double? Crossing(float a, float b) =>
        (a - Half) * (b - Half) < 0 ? (a - Half) / (a - (double)b) : null;

    /// <summary>
    /// The farthest a material boundary lies from the true shore under the old rule, with one diagonal: in each cell whose
    /// two triangles differ, the diagonal between them is the boundary, and its ends are its farthest points.
    /// </summary>
    private static double WorstMajorityEdge(FarShore.Point?[,] points, double nx, double nz, double centre)
    {
        double worst = 0;
        bool Wet(int i, int j) => points[i, j]!.Value.Wet;
        bool Majority(bool a, bool b, bool c) => (a ? 1 : 0) + (b ? 1 : 0) + (c ? 1 : 0) >= 2;
        for (int j = 1; j < Side - 2; j++)
        for (int i = 1; i < Side - 2; i++)
        {
            bool a = Wet(i, j), b = Wet(i + 1, j), c = Wet(i, j + 1), d = Wet(i + 1, j + 1);
            if (Majority(a, c, d) == Majority(a, d, b)) continue;
            worst = Math.Max(worst, Math.Max(Away(i, j, nx, nz, centre), Away(i + 1, j + 1, nx, nz, centre)));
        }

        return worst;
    }

    /// <summary>How far a lattice point (in cells) lies from the shore line n.p = centre, in metres.</summary>
    private static double Away(double i, double j, double nx, double nz, double centre) =>
        Math.Abs((nx * i * Cell) + (nz * j * Cell) - centre);
}
