using System.Text;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// One vertex of a river centreline; the water surface never rises downstream. Wet is how much of its water runs on the surface
/// there (#11330): 1 for a river, 0 along a stretch whose stream has sunk into limestone (<see cref="KarstStreams"/>), and
/// between the two where it dwindles toward a sink or gathers below a rising.
/// </summary>
internal readonly record struct RiverPoint(double X, double Z, double Surface, double HalfWidth, double Depth, double Wet = 1);

/// <summary>
/// Pure river-reach shaping and drainage-shape serialization shared between <see cref="MapRivers"/>, <see cref="MapDrainage"/>
/// and the golden-seed wildlife chart (#10616): turns a reach's lattice points into the smoothed, resampled, meandering
/// <see cref="RiverPoint"/> sequence that gameplay uses.
/// </summary>
internal static class RiverShaping
{
    internal const double WetStart = 0.5, WetFull = 0.9;

    /// <summary>The share of a channel's depth its water fills at a wetness: none below the start, all from the full.</summary>
    internal static double WaterShare(double wet) =>
        wet >= WetFull ? 1 : wet <= WetStart ? 0 : MapNoise.Smooth((wet - WetStart) / (WetFull - WetStart));
    internal const double IndexCell = 2048;
    internal const double ShapeMargin = 256;
    internal const ulong ReachSalt = 0x2545F4914F6CDD1DUL;

    private const int SmoothingPasses = 3;
    private const double ResampleSpacing = 6;
    private const double MeanderPerHalfWidth = 2.2;
    private const double MeanderSpacingFraction = 0.33;
    private const double MeanderWavelengthPerHalfWidth = 18;
    private const double MinimumMeanderWavelength = 60;
    private const double MeanderFlatSlope = 0.004;
    private const double MeanderSteepSlope = 0.04;
    private const double SteepMeander = 0.4;
    private const double WanderWavelength = 300;
    private const double WanderSpacingFraction = 0.45;
    private const double JoinTaper = 90;
    private const double SteepWander = 0.6;
    private const double NoiseSwing = 2.2;
    private const ulong MeanderSalt = 0x8CB92BA72F3D8DD7UL;

    /// <summary>
    /// Shapes one reach's lattice points into its continuous meandering centreline.
    /// </summary>
    internal static RiverPoint[] Shape(double spacing, IReadOnlyList<RiverPoint> latticePoints, ulong seed, int index)
    {
        if (latticePoints.Count == 0) return [];
        List<RiverPoint> points = [.. latticePoints];
        for (int pass = 0; pass < SmoothingPasses; pass++) points = Chaikin(points);
        List<RiverPoint> even = Resample(points);
        double length = 0;
        double[] along = new double[even.Count];
        for (int k = 1; k < even.Count; k++) along[k] = length += Math.Sqrt(Square(even[k].X - even[k - 1].X) + Square(even[k].Z - even[k - 1].Z));
        double drop = even[0].Surface - even[^1].Surface;
        double slope = length > 0 ? drop / length : 0;
        double calm = 1 - ((1 - SteepMeander) * MapNoise.Smooth(Math.Clamp((slope - MeanderFlatSlope) / (MeanderSteepSlope - MeanderFlatSlope), 0, 1)));
        RiverPoint[] shaped = new RiverPoint[even.Count];
        ulong reachSeed = seed ^ MeanderSalt ^ ((ulong)index * GenerationConstants.CoordinateXMultiplier);
        for (int k = 0; k < even.Count; k++)
        {
            RiverPoint p = even[k];
            int a = Math.Max(0, k - 1), b = Math.Min(even.Count - 1, k + 1);
            double tx = even[b].X - even[a].X, tz = even[b].Z - even[a].Z, tl = Math.Sqrt((tx * tx) + (tz * tz));
            if (tl == 0) { shaped[k] = p; continue; }
            double wavelength = Math.Max(MinimumMeanderWavelength, MeanderWavelengthPerHalfWidth * p.HalfWidth);
            double amplitude = Math.Min(MeanderPerHalfWidth * p.HalfWidth, MeanderSpacingFraction * spacing) * calm;
            double taper = MapNoise.Smooth(Math.Clamp(Math.Min(along[k], length - along[k]) / Math.Min(JoinTaper, length / 4), 0, 1));
            double wander = WanderSpacingFraction * spacing * Math.Max(calm, SteepWander);
            double offset = taper * ((amplitude * Swing(MapNoise.Gradient(reachSeed, along[k] / wavelength, 0.5)))
                + (wander * Swing(MapNoise.Gradient(reachSeed, along[k] / WanderWavelength, 3.5))));
            shaped[k] = p with { X = p.X - (tz / tl * offset), Z = p.Z + (tx / tl * offset) };
        }

        return shaped;
    }

    private static double Swing(double noise) => Math.Clamp(noise * NoiseSwing, -1, 1);

    private static List<RiverPoint> Chaikin(List<RiverPoint> points)
    {
        if (points.Count < 3) return points;
        List<RiverPoint> result = [points[0]];
        for (int k = 0; k + 1 < points.Count; k++)
        {
            result.Add(Mix(points[k], points[k + 1], 0.25));
            result.Add(Mix(points[k], points[k + 1], 0.75));
        }

        result.Add(points[^1]);
        return result;
    }

    private static List<RiverPoint> Resample(List<RiverPoint> points)
    {
        List<RiverPoint> result = [points[0]];
        double carried = 0;
        for (int k = 0; k + 1 < points.Count; k++)
        {
            RiverPoint a = points[k], b = points[k + 1];
            double length = Math.Sqrt(Square(b.X - a.X) + Square(b.Z - a.Z));
            double position = ResampleSpacing - carried;
            while (position < length)
            {
                result.Add(Mix(a, b, position / length));
                position += ResampleSpacing;
            }

            carried = length - (position - ResampleSpacing);
        }

        if (result[^1] != points[^1]) result.Add(points[^1]);
        return result;
    }

    private static RiverPoint Mix(RiverPoint a, RiverPoint b, double t) => new(
        a.X + ((b.X - a.X) * t), a.Z + ((b.Z - a.Z) * t), a.Surface + ((b.Surface - a.Surface) * t),
        a.HalfWidth + ((b.HalfWidth - a.HalfWidth) * t), a.Depth + ((b.Depth - a.Depth) * t), a.Wet + ((b.Wet - a.Wet) * t));

    private static double Square(double v) => v * v;
}

/// <summary>
/// Serialized reach lattice data (<c>drainage-shape.bin</c>) and spatial reach index matching <see cref="MapDrainage"/>:
/// carries every reach's exact lattice coordinates, endpoint surfaces, per-node half-widths and karst wetness so tools such
/// as <c>DataCheck</c> can shape reaches on demand identically to gameplay without regenerating the continent.
/// </summary>
internal sealed class DrainageShape
{
    private const uint Magic = 0x48535244; // "DRSH"
    private const int FormatVersion = 1;

    private readonly Dictionary<int, RiverPoint[]> lattice;
    private readonly Dictionary<long, List<int>> index = [];

    private DrainageShape(double spacing, ulong shapeSeed, Dictionary<int, RiverPoint[]> lattice)
    {
        Spacing = spacing;
        ShapeSeed = shapeSeed;
        this.lattice = lattice;
        foreach ((int reachId, RiverPoint[] nodes) in lattice.OrderBy(pair => pair.Key))
        {
            HashSet<long> cells = [];
            foreach (RiverPoint node in nodes)
            {
                for (long cz = Cell(node.Z - RiverShaping.ShapeMargin); cz <= Cell(node.Z + RiverShaping.ShapeMargin); cz++)
                for (long cx = Cell(node.X - RiverShaping.ShapeMargin); cx <= Cell(node.X + RiverShaping.ShapeMargin); cx++)
                    cells.Add(Key(cx, cz));
            }

            foreach (long cell in cells)
            {
                if (!index.TryGetValue(cell, out List<int>? list)) index[cell] = list = [];
                list.Add(reachId);
            }
        }
    }

    internal double Spacing { get; }

    internal ulong ShapeSeed { get; }

    internal int ReachCount => lattice.Count;

    internal static DrainageShape FromLattice(double spacing, ulong shapeSeed, IReadOnlyList<(int Id, RiverPoint[] Lattice)> reaches)
    {
        Dictionary<int, RiverPoint[]> map = new(reaches.Count);
        foreach ((int id, RiverPoint[] points) in reaches) map[id] = points;
        return new DrainageShape(spacing, shapeSeed, map);
    }

    /// <summary>The ids of reaches near a rectangle of the world, in ascending reach order, matching <see cref="MapDrainage.ReachesWithin"/>.</summary>
    internal SortedSet<int> ReachesWithin(double minX, double minZ, double maxX, double maxZ)
    {
        SortedSet<int> found = [];
        for (long cz = Cell(minZ); cz <= Cell(maxZ); cz++)
        for (long cx = Cell(minX); cx <= Cell(maxX); cx++)
            if (index.TryGetValue(Key(cx, cz), out List<int>? list)) found.UnionWith(list);
        return found;
    }

    /// <summary>Shapes one reach identically to <see cref="MapDrainage.Shaped"/>.</summary>
    internal RiverPoint[] Shaped(int reachId) =>
        lattice.TryGetValue(reachId, out RiverPoint[]? points)
            ? RiverShaping.Shape(Spacing, points, ShapeSeed, reachId)
            : [];

    /// <summary>Writes the reach lattice records in a compact binary file (<c>drainage-shape.bin</c>).</summary>
    internal static void Write(string path, double spacing, ulong shapeSeed, IReadOnlyList<(int Id, RiverPoint[] Lattice)> reaches)
    {
        using FileStream stream = File.Create(path);
        Write(stream, spacing, shapeSeed, reaches);
    }

    internal static void Write(Stream stream, double spacing, ulong shapeSeed, IReadOnlyList<(int Id, RiverPoint[] Lattice)> reaches)
    {
        using BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(FormatVersion);
        writer.Write(spacing);
        writer.Write(shapeSeed);
        writer.Write(reaches.Count);
        foreach ((int id, RiverPoint[] nodes) in reaches)
        {
            writer.Write(id);
            writer.Write(nodes.Length);
            double startSurface = nodes.Length > 0 ? nodes[0].Surface : 0;
            double endSurface = nodes.Length > 0 ? nodes[^1].Surface : 0;
            writer.Write(startSurface);
            writer.Write(endSurface);
            foreach (RiverPoint node in nodes)
            {
                writer.Write(node.X);
                writer.Write(node.Z);
                writer.Write(node.HalfWidth);
                writer.Write((byte)(node.Wet >= 0.5 ? 1 : 0));
            }
        }
    }

    /// <summary>Reads <c>drainage-shape.bin</c> written by <see cref="Write(string, double, ulong, IReadOnlyList{ValueTuple{int, RiverPoint[]}})"/>.</summary>
    internal static DrainageShape Read(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Read(stream);
    }

    internal static DrainageShape Read(Stream stream)
    {
        using BinaryReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
        uint magic = reader.ReadUInt32();
        if (magic != Magic) throw new InvalidDataException($"drainage-shape.bin has invalid magic 0x{magic:X8}.");
        int version = reader.ReadInt32();
        if (version != FormatVersion) throw new InvalidDataException($"drainage-shape.bin version {version} is unsupported (expected {FormatVersion}).");
        double spacing = reader.ReadDouble();
        ulong shapeSeed = reader.ReadUInt64();
        int count = reader.ReadInt32();
        Dictionary<int, RiverPoint[]> map = new(count);
        for (int r = 0; r < count; r++)
        {
            int id = reader.ReadInt32();
            int nodeCount = reader.ReadInt32();
            double startSurface = reader.ReadDouble();
            double endSurface = reader.ReadDouble();
            RiverPoint[] nodes = new RiverPoint[nodeCount];
            for (int k = 0; k < nodeCount; k++)
            {
                double x = reader.ReadDouble();
                double z = reader.ReadDouble();
                double halfWidth = reader.ReadDouble();
                double wet = reader.ReadByte() != 0 ? 1 : 0;
                double t = nodeCount > 1 ? k / (double)(nodeCount - 1) : 0;
                double surface = startSurface + ((endSurface - startSurface) * t);
                nodes[k] = new RiverPoint(x, z, surface, halfWidth, 0, wet);
            }

            map[id] = nodes;
        }

        return new DrainageShape(spacing, shapeSeed, map);
    }

    private static long Cell(double v) => (long)Math.Floor(v / RiverShaping.IndexCell);

    private static long Key(long x, long z) => unchecked((x << 32) ^ (z & 0xFFFF_FFFFL));
}
