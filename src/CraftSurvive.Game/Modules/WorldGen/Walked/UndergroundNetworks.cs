using System.Numerics;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// One end of a trunk on a system (#11260): the box it leaves, the port on that box's face, and the trunk's half from just
/// inside that face out to the trunk's middle, a <see cref="TrunkStepMetres"/> step apart along its main axis, so the
/// terrain carves it as it carves a mouth's tendril.
/// </summary>
internal sealed record UndergroundTrunkEnd(string TrunkId, string OtherSystem, int BoxIndex, UndergroundFace Face, float PortU, float PortV,
    IReadOnlyList<Vector3> HalfPath, float LengthMetres)
{
    /// <summary>The trunk's path points' spacing along its main axis, as a tendril's.</summary>
    internal const float TrunkStepMetres = 2f;

    /// <summary>Its port's radius on the box: a trunk's, or an underway's (#11260).</summary>
    internal float Radius { get; init; } = UndergroundNetworks.TrunkPortRadius;

    /// <summary>Its passage's section against a tendril's.</summary>
    internal float Scale { get; init; } = UndergroundNetworks.TrunkPortRadius / CavePlacement.TendrilHalfHeight;
}

/// <summary>Why a pair of systems close enough to join did not (#11260), for the census.</summary>
internal enum UndergroundJoinRefusal : byte
{
    /// <summary>Their lowest levels lie more than <see cref="UndergroundNetworks.MostLevelsApart"/> boxes' height apart.</summary>
    Level,

    /// <summary>The trunk between them would climb or fall too steeply to walk.</summary>
    Grade,

    /// <summary>The rock between them is not limestone all the way.</summary>
    Rock,

    /// <summary>A valley floor lower than the trunk lies between them: the valley would have drained it.</summary>
    Valley,

    /// <summary>The network either would join is already at its most systems.</summary>
    Cap,
}

/// <summary>A region tile's networks (#11260): which network each system belongs to, its trunk ends, and the census.</summary>
internal sealed record UndergroundNetworkTile(int TileX, int TileZ, IReadOnlyDictionary<string, string> NetworkOf,
    IReadOnlyDictionary<string, IReadOnlyList<UndergroundTrunkEnd>> TrunksOf, int Trunks, IReadOnlyDictionary<UndergroundJoinRefusal, int> Refused,
    IReadOnlyList<float> TrunkLengths, double Milliseconds)
{
    /// <summary>A system with its network and its trunk ends.</summary>
    internal UndergroundSystem Apply(UndergroundSystem system) =>
        NetworkOf.TryGetValue(system.Id, out string? network)
            ? system with { NetworkId = network, Trunks = TrunksOf.TryGetValue(system.Id, out IReadOnlyList<UndergroundTrunkEnd>? ends) ? ends : [] }
            : system;
}

/// <summary>
/// The underworld's networks (#11260; Patch, 2026-12-01, board den-01M8PCQV82DTP09F6ZJ59EQT7P; wiki: Combat and delving,
/// "Systems join into an underworld"): nearby systems join into networks of at most <see cref="MostSystems"/>, each join a
/// trunk, a long natural passage carved between the two systems' lowest levels. Two systems join when their lowest levels'
/// boxes come within <see cref="JoinMetres"/>, those levels lie within a box's height, the trunk between them can be walked,
/// the rock between them is limestone, and no valley floor lower than the trunk lies between them. Joins are made nearest
/// first, and a network stops growing at its cap. Networks are made within a region tile, so a system's network is known
/// from its own tile alone.
/// </summary>
internal static class UndergroundNetworks
{
    internal const double JoinMetres = 1_000;
    internal const int MostSystems = 20;

    /// <summary>How many box heights apart two systems' lowest levels may lie and still join (Patch, 2026-12-01: two).</summary>
    internal const int MostLevelsApart = 2;

    /// <summary>A trunk's port: this far above its box's floor, and its radius (a passage 4 to 5 m across).</summary>
    internal const float TrunkPortHeight = 12f, TrunkPortRadius = 2.2f;

    /// <summary>The steepest a trunk climbs or falls along its length: walkable both ways.</summary>
    internal const double MostGrade = 0.25;

    /// <summary>How far the rock is read between samples, and how much rock a trunk keeps over it.</summary>
    private const double RockStepMetres = 64, GroundStepMetres = 16, TrunkCoverMetres = 10;

    /// <summary>How far into its box a trunk's half starts, so it meets the box's own port passage.</summary>
    internal const float IntoBoxMetres = 4f;

    /// <summary>The farthest a trunk's half reaches from its box's face: half the join distance, and the run into the box.</summary>
    internal const float LongestHalfMetres = (float)(JoinMetres / 2) + IntoBoxMetres + 16f;

    internal const float PortFaceMargin = 14f;

    private sealed record Candidate(int A, int B, UndergroundBox BoxA, UndergroundBox BoxB, bool AlongX, double Gap);

    /// <summary>A tile's networks from its systems (each already cut and gated).</summary>
    internal static UndergroundNetworkTile Build(int tileX, int tileZ, IReadOnlyList<UndergroundSystem> systems, WorldMap continent, Func<double, double, double> ground)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        UndergroundSystem[] ordered = [.. systems.OrderBy(s => s.Id, StringComparer.Ordinal)];
        Dictionary<UndergroundJoinRefusal, int> refused = Enum.GetValues<UndergroundJoinRefusal>().ToDictionary(r => r, _ => 0);
        List<(Candidate Candidate, Vector3 PortA, Vector3 PortB, UndergroundFace FaceA, UndergroundFace FaceB, float UA, float UB)> joins = [];
        for (int a = 0; a < ordered.Length; a++)
        for (int b = a + 1; b < ordered.Length; b++)
        {
            if (Nearest(ordered[a], ordered[b], a, b) is not Candidate c) continue;
            if (Math.Abs(c.BoxA.OriginY - c.BoxB.OriginY) > MostLevelsApart * c.BoxA.ChunksY * 16)
            {
                refused[UndergroundJoinRefusal.Level]++;
                continue;
            }

            (Vector3 pa, UndergroundFace fa, float ua) = Port(c.BoxA, c.BoxB, c.AlongX);
            (Vector3 pb, UndergroundFace fb, float ub) = Port(c.BoxB, c.BoxA, c.AlongX);
            double run = Math.Sqrt(((pb.X - pa.X) * (pb.X - pa.X)) + ((pb.Z - pa.Z) * (pb.Z - pa.Z)));
            if (run > 0 && Math.Abs(pb.Y - pa.Y) / run > MostGrade)
            {
                refused[UndergroundJoinRefusal.Grade]++;
                continue;
            }

            if (!Limestone(continent, pa, pb))
            {
                refused[UndergroundJoinRefusal.Rock]++;
                continue;
            }

            if (!Covered(ground, pa, pb))
            {
                refused[UndergroundJoinRefusal.Valley]++;
                continue;
            }

            joins.Add((c, pa, pb, fa, fb, ua, ub));
        }

        // Nearest first, each network capped (Kruskal).
        int[] parent = [.. Enumerable.Range(0, ordered.Length)];
        int[] size = [.. Enumerable.Repeat(1, ordered.Length)];
        int Find(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }

        Dictionary<string, List<UndergroundTrunkEnd>> ends = [];
        List<float> lengths = [];
        int trunks = 0;
        foreach (var join in joins.OrderBy(j => j.Candidate.Gap).ThenBy(j => ordered[j.Candidate.A].Id, StringComparer.Ordinal).ThenBy(j => ordered[j.Candidate.B].Id, StringComparer.Ordinal))
        {
            int ra = Find(join.Candidate.A), rb = Find(join.Candidate.B);
            if (ra == rb) continue;
            if (size[ra] + size[rb] > MostSystems)
            {
                refused[UndergroundJoinRefusal.Cap]++;
                continue;
            }

            parent[rb] = ra;
            size[ra] += size[rb];
            UndergroundSystem sa = ordered[join.Candidate.A], sb = ordered[join.Candidate.B];
            string id = $"tr:{sa.Id}:{sb.Id}";
            Vector3 middle = (join.PortA + join.PortB) * 0.5f;
            float length = Vector3.Distance(join.PortA, join.PortB);
            Add(ends, sa.Id, new UndergroundTrunkEnd(id, sb.Id, join.Candidate.BoxA.Index, join.FaceA, join.UA, TrunkPortHeight,
                Half(join.PortA, middle, join.FaceA), length));
            Add(ends, sb.Id, new UndergroundTrunkEnd(id, sa.Id, join.Candidate.BoxB.Index, join.FaceB, join.UB, TrunkPortHeight,
                Half(join.PortB, middle, join.FaceB), length));
            lengths.Add(length);
            trunks++;
        }

        Dictionary<string, string> networkOf = [];
        foreach (IGrouping<int, int> group in Enumerable.Range(0, ordered.Length).GroupBy(Find).Where(g => g.Count() > 1))
        {
            string network = $"net:{ordered[group.Min()].Id}";
            foreach (int i in group) networkOf[ordered[i].Id] = network;
        }

        return new UndergroundNetworkTile(tileX, tileZ, networkOf, ends.ToDictionary(e => e.Key, e => (IReadOnlyList<UndergroundTrunkEnd>)e.Value), trunks, refused, lengths,
            System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private static void Add(Dictionary<string, List<UndergroundTrunkEnd>> ends, string system, UndergroundTrunkEnd end)
    {
        if (!ends.TryGetValue(system, out List<UndergroundTrunkEnd>? list)) ends[system] = list = [];
        list.Add(end);
    }

    /// <summary>The nearest pair of the two systems' lowest-level boxes within the join distance, and the axis between them.</summary>
    private static Candidate? Nearest(UndergroundSystem a, UndergroundSystem b, int ia, int ib)
    {
        Candidate? best = null;
        int lowA = a.Boxes.Min(x => x.GridY), lowB = b.Boxes.Min(x => x.GridY);
        foreach (UndergroundBox x in a.Boxes.Where(x => x.GridY == lowA))
        foreach (UndergroundBox y in b.Boxes.Where(y => y.GridY == lowB))
        {
            double sepX = Math.Max(0, Math.Max(x.OriginX - (y.OriginX + (y.ChunksX * 16)), y.OriginX - (x.OriginX + (x.ChunksX * 16))));
            double sepZ = Math.Max(0, Math.Max(x.OriginZ - (y.OriginZ + (y.ChunksZ * 16)), y.OriginZ - (x.OriginZ + (x.ChunksZ * 16))));
            if (sepX == 0 && sepZ == 0) continue;
            double gap = Math.Sqrt((sepX * sepX) + (sepZ * sepZ));
            if (gap > JoinMetres || (best is Candidate known && known.Gap <= gap)) continue;
            best = new Candidate(ia, ib, x, y, sepX >= sepZ, gap);
        }

        return best;
    }

    /// <summary>A trunk's port on a box's face toward the other box: along the face as near the other box as the margins allow.</summary>
    private static (Vector3 Port, UndergroundFace Face, float U) Port(UndergroundBox box, UndergroundBox other, bool alongX)
    {
        float sx = box.ChunksX * 16f, sz = box.ChunksZ * 16f;
        double cx = box.OriginX + (sx * 0.5), cz = box.OriginZ + (sz * 0.5);
        double ox = other.OriginX + (other.ChunksX * 8.0), oz = other.OriginZ + (other.ChunksZ * 8.0);
        float y = (float)box.OriginY + TrunkPortHeight;
        if (alongX)
        {
            bool plus = ox > cx;
            float u = (float)Math.Clamp(oz - box.OriginZ, PortFaceMargin, sz - PortFaceMargin);
            return (new Vector3((float)(plus ? box.OriginX + sx : box.OriginX), y, (float)box.OriginZ + u), plus ? UndergroundFace.PosX : UndergroundFace.NegX, MathF.Round(u, 1));
        }

        bool forward = oz > cz;
        float v = (float)Math.Clamp(ox - box.OriginX, PortFaceMargin, sx - PortFaceMargin);
        return (new Vector3((float)box.OriginX + v, y, (float)(forward ? box.OriginZ + sz : box.OriginZ)), forward ? UndergroundFace.PosZ : UndergroundFace.NegZ, MathF.Round(v, 1));
    }

    /// <summary>A trunk's half from just inside its port's face out to the middle, a step apart along the face's outward axis.</summary>
    internal static IReadOnlyList<Vector3> Half(Vector3 port, Vector3 middle, UndergroundFace face)
    {
        (int nx, int nz) = face switch
        {
            UndergroundFace.PosX => (1, 0),
            UndergroundFace.NegX => (-1, 0),
            UndergroundFace.PosZ => (0, 1),
            _ => (0, -1),
        };
        Vector3 start = port - new Vector3(nx * IntoBoxMetres, 0f, nz * IntoBoxMetres);
        float run = ((middle.X - start.X) * nx) + ((middle.Z - start.Z) * nz);
        int steps = Math.Max(1, (int)MathF.Ceiling(run / UndergroundTrunkEnd.TrunkStepMetres));
        Vector3[] path = new Vector3[steps + 1];
        for (int n = 0; n <= steps; n++)
        {
            float t = (float)n / steps;
            path[n] = Vector3.Lerp(start, middle, t);
        }

        return path;
    }

    private static bool Limestone(WorldMap continent, Vector3 a, Vector3 b)
    {
        double run = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Z - a.Z) * (b.Z - a.Z)));
        int n = Math.Max(1, (int)Math.Ceiling(run / RockStepMetres));
        for (int i = 0; i <= n; i++)
        {
            double t = (double)i / n;
            if (UndergroundPlan.SolubilityAt(continent, a.X + ((b.X - a.X) * t), a.Z + ((b.Z - a.Z) * t)) < UndergroundPlan.KarstThreshold) return false;
        }

        return true;
    }

    private static bool Covered(Func<double, double, double> ground, Vector3 a, Vector3 b)
    {
        double run = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Z - a.Z) * (b.Z - a.Z)));
        int n = Math.Max(1, (int)Math.Ceiling(run / GroundStepMetres));
        for (int i = 0; i <= n; i++)
        {
            double t = (double)i / n;
            double y = a.Y + ((b.Y - a.Y) * t) + (UndergroundPlanner.TrunkHalfHeight);
            if (ground(a.X + ((b.X - a.X) * t), a.Z + ((b.Z - a.Z) * t)) < y + TrunkCoverMetres) return false;
        }

        return true;
    }
}
