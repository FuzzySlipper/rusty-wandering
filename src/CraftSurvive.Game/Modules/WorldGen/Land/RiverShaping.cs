global using NearRiver = RustyWorlds.Land.NearRiver;
global using RiverPoint = RustyWorlds.Land.RiverPoint;
using System.Text;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// This game's numbers for rivers and lakes, and how a reach becomes a winding line. Rusty Worlds draws the line and knows what a
/// river is (<see cref="RiverPoint"/>, <see cref="NearRiver"/>); its <c>Wet</c> is 1 for a river and 0 along a stretch whose stream has
/// sunk into limestone (#11330, <see cref="KarstStreams"/>).
/// </summary>
internal static class RiverShaping
{
    /// <summary>
    /// The water's numbers. <c>Runoff</c> is the world's water budget (#9874): a temperate maritime climate's metres a year for each unit of
    /// relative rain. It changes nothing the simulation does; it makes a river a creek or a great river. A channel's size follows from its
    /// flow by hydraulic geometry: a canoe river of 5 m³/s is about 10 m wide, and a great one of 250 m³/s about 70 m.
    /// </summary>
    internal static WaterSettings Water { get; } = new()
    {
        Runoff = 0.6,
        RiverFrom = 1,
        WidthPerRootFlow = 4.5,
        LeastHalfWidth = 1.6,
        DepthPerFlow = 0.35,
        DepthExponent = 0.4,
        LeastDepth = 1.2,
        BankPerHalfWidth = 2,
        LeastBank = 5,
        BankHeight = 0.6,
        // Banks go on through a lake and into the sea, as in every world so far. Letting them run out there makes other land, and so
        // takes a new generator version.
        BanksRunOut = 0,
        // The same goes for the last metres of a river, which stand a little above the lake or sea it runs into.
        LevelsOut = 0,
        QuietBanks = 2.5,
        Meander = 2.2,
        MeanderLength = 18,
        LeastMeanderLength = 60,
        MeanderSlope = 0.004,
        StraightSlope = 0.04,
        StraightMeander = 0.4,
        // Erosion's own pits are at most about 4 m deep; a lake's basin is deeper.
        LeastLakeDepth = 8,
        LakeShore = 0.5,
        DryingUp = 0.3,
        DryingUpInHeat = 1.7,
        PlayaShare = 0.25,
    };

    /// <summary>
    /// What a canoe, a laden river boat and a great river's traffic need of a river (#9875), and how it floods (#9878): a wet climate's
    /// rivers swell less against their mean than a dry one's. Towns, boats, trails and the stage all go by these.
    /// </summary>
    internal static WaterwaySettings Waterways { get; } = new()
    {
        CanoeFlow = 5, BoatFlow = 40, GreatFlow = 150,
        CanoeGradient = 0.01, BoatGradient = 0.002, GreatGradient = 0.001,
        FordGradient = 0.002,
        DampSwelling = 3, DrySwelling = 7,
        StormMargin = 1, FloodPlainWidths = 20,
        IncisedGradient = 0.01, BraidGradient = 0.012, BraidExponent = -0.44,
        Roughness = 0.035, Slowest = 0.2, Fastest = 3, LeastGradient = 1e-4,
    };

    /// <summary>At which wetness a river's water gives out, and from which it fills its channel.</summary>
    internal const double WetStart = Rivers.RunsOut, WetFull = Rivers.StillFull;

    /// <summary>The squares <see cref="DrainageShape"/> finds reaches by, and how far a reach may stray from its nodes (m).</summary>
    internal const double IndexCell = 2048;
    internal const double ShapeMargin = 256;

    /// <summary>A reach's points as the winding line that is walked beside.</summary>
    internal static RiverPoint[] Shape(double spacing, IReadOnlyList<RiverPoint> latticePoints, ulong seed, int index) =>
        RiverLine.Wind(spacing, latticePoints, Water, seed, index);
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
