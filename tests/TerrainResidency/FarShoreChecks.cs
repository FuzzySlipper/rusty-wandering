using System.Globalization;
using System.Text.RegularExpressions;
using CraftSurvive.Game.Modules.Terrain;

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
            Check.That(layers[FarGroundBlend.WaterLayer] == FarShore.WaterMap && layers[FarGroundBlend.IceLayer] == FarShore.IceMap,
                $"the {set} set carries water and ice as its fifth and sixth layers");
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

        NearFadesIntoFar();

        // A traced river (#11387) draws below its ground: its line weighs over half, so its water runs on along the line, and the
        // banks a cell away none.
        FarShore.Point traced = new(4, 1, true, true, false), bank = new(6, 0, false, false, false);
        float line = FarShore.At((dx, dz) => dz == 0 ? traced : bank, Cell).Water;
        float beside = FarShore.At((dx, dz) => dz == 1 ? traced : bank, Cell).Water;
        Check.That(line > Half && beside == 0f, $"a traced river's line weighs {line:F2} and the bank beside it {beside:F2}");
    }

    /// <summary>
    /// The near water fades into the far water's look over its last band (#11467): the shader's far colour is the far water's
    /// (<see cref="FarShore.WaterSrgb"/>, in linear light), as the generator writes its map, and its roughness the ground's.
    /// </summary>
    private static void NearFadesIntoFar()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, ShaderPath))) root = Path.GetDirectoryName(root);
        Check.That(root is not null, "the water shader is found");
        if (root is null) return;
        string wgsl = File.ReadAllText(Path.Combine(root, ShaderPath));
        string generator = File.ReadAllText(Path.Combine(root, GeneratorPath));
        string ground = File.ReadAllText(Path.Combine(root, GroundMaterialsPath));
        static double[] Numbers(string text) =>
            [.. text.Split(',').Select(v => v.Trim()).Select(v => v.StartsWith("0x", StringComparison.Ordinal)
                ? int.Parse(v[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : double.Parse(v, CultureInfo.InvariantCulture))];
        static double Linear(byte srgb) => srgb / 255d <= 0.04045 ? srgb / 255d / 12.92 : Math.Pow(((srgb / 255d) + 0.055) / 1.055, 2.4);

        Match colour = Regex.Match(wgsl, @"const FAR_WATER_COLOR: vec3<f32> = vec3<f32>\(([^)]*)\);");
        Match roughness = Regex.Match(wgsl, @"const FAR_WATER_ROUGHNESS: f32 = ([0-9.]+);");
        Match written = Regex.Match(generator, @"WATER_SRGB = \(([^)]*)\)");
        Match groundRoughness = Regex.Match(ground, @"const float Roughness = ([0-9.]+)f;");
        (byte r, byte g, byte b) = FarShore.WaterSrgb;
        double[] linear = [Linear(r), Linear(g), Linear(b)];
        Check.That(colour.Success && Numbers(colour.Groups[1].Value).Zip(linear).All(pair => Math.Abs(pair.First - pair.Second) < ColourTolerance),
            $"the near water fades into the far water's colour (shader {colour.Groups[1].Value}, far water {string.Join(", ", linear.Select(v => v.ToString("F4", CultureInfo.InvariantCulture)))})");
        Check.That(written.Success && Numbers(written.Groups[1].Value).SequenceEqual([r, g, b]),
            $"the far water's map is written in FarShore.WaterSrgb ({written.Groups[1].Value})");
        Check.That(roughness.Success && groundRoughness.Success && roughness.Groups[1].Value == groundRoughness.Groups[1].Value,
            $"the near water fades to the ground's roughness ({roughness.Groups[1].Value} against {groundRoughness.Groups[1].Value})");
    }

    private const string ShaderPath = "content/game/shaders/water-flow.wgsl";
    private const string GeneratorPath = "authoring/tools/generators/make-far-water.py";
    private const string GroundMaterialsPath = "src/CraftSurvive.Game/Modules/Terrain/TerrainGroundMaterials.cs";

    /// <summary>How near the shader's linear colour must be to the far water's: its four decimals.</summary>
    private const double ColourTolerance = 1e-4;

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
