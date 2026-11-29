namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>One point of a canyon's centreline: where its floor stands (metres), how deep it is cut below its rim, how wide its floor is either side, and the rock its walls are.</summary>
internal readonly record struct CanyonPoint(double X, double Z, double Floor, double Depth, double FloorHalfWidth, RockKind Rock);

/// <summary>
/// A canyon (#11227): its centreline, downstream last, and the source that cut it. A natural canyon follows a reach of
/// the walked drainage (its <see cref="Reach"/>); a canyon of another source may follow no reach (-1).
/// </summary>
internal sealed record Canyon(int Reach, CanyonPoint[] Points, CanyonSource Source = CanyonSource.Natural);

/// <summary>What cut a canyon (#11227). Append only: stored as a byte in exports.</summary>
internal enum CanyonSource : byte
{
    /// <summary>A river crossing high, dry, layered rock (<see cref="CanyonRule"/>).</summary>
    Natural,

    /// <summary>
    /// A disaster-cut network under a ruined city, filled and buried, then dug out again (Patch, 2026-11-28, under
    /// consideration on the board): it would follow the old city's pattern, not the drainage. Not built.
    /// </summary>
    Ruin,
}

/// <summary>
/// A canyon source's setting (#11227): its name, whether the generator places it, and its strength: how far its rivers are
/// re-graded into their canyons (1 fully; 0 places none). A canyon's depth follows from the river as it is finally cut.
/// </summary>
internal sealed record CanyonSourceSetting(CanyonSource Source, string Name, bool Built, double Strength, string About);

/// <summary>
/// The canyon sources and their settings (#11227), one per <see cref="CanyonSource"/>: each is its own influence, seen and
/// switched apart, so one tuned too strong shows against the other.
/// </summary>
internal static class CanyonSources
{
    internal static IReadOnlyList<CanyonSourceSetting> All { get; } =
    [
        new(CanyonSource.Natural, "Natural canyons", Built: true, Strength: 1,
            "Where a river crosses high, dry, layered rock well above its base level, it cuts a canyon (CanyonRule)."),
        new(CanyonSource.Ruin, "Ruin canyons", Built: false, Strength: 0,
            "A disaster-cut network under a ruined city, buried and dug out again, following the city's pattern. Under consideration on the board; not built."),
    ];

    internal static CanyonSourceSetting Of(CanyonSource source) => All[(int)source];
}

/// <summary>The canyon whose cut reaches a point: how far its centreline is, and its floor, depth, floor half-width and rock there.</summary>
internal readonly record struct CanyonInfluence(double Distance, double Floor, double Depth, double FloorHalfWidth, RockKind Rock);

/// <summary>
/// The canyons of a continent (#11227), resolved per point after the region tiles, as the rivers are: the layer the
/// walked ground, the far ground and the atlas all read, so a canyon is one fact everywhere. A canyon follows a reach
/// of the walked drainage, so its river runs along its floor by construction and nothing is rerouted.
/// <para>
/// Its cross-section (<see cref="CanyonProfile"/>): a level floor about the river, then walls that climb to the rim in
/// steps of the rock's bedding, each step a near-vertical cliff and a bench; massive rock is one cliff. Beyond the rim
/// the ground is raised to an apron falling gently away from it, so the plateau runs level to the edge instead of
/// sloping into the valley the region tiles eroded; where the ground stands higher than the rim, the wall goes on up
/// into it. Walls are bare stone with no walked noise, so dual contouring meets a clean step.
/// </para>
/// </summary>
internal sealed class MapCanyons
{
    /// <summary>The spatial index's cell, metres.</summary>
    private const double IndexCell = 512;

    private readonly IReadOnlyList<Canyon> canyons;
    private readonly Dictionary<long, List<(int Canyon, int Segment)>> index = [];

    internal MapCanyons(IReadOnlyList<Canyon> canyons)
    {
        this.canyons = canyons;
        for (int c = 0; c < canyons.Count; c++)
        {
            CanyonPoint[] points = canyons[c].Points;
            for (int s = 0; s + 1 < points.Length; s++)
            {
                CanyonPoint a = points[s], b = points[s + 1];
                double reach = Math.Max(CanyonProfile.Reach(a), CanyonProfile.Reach(b));
                for (long cz = Cell(Math.Min(a.Z, b.Z) - reach); cz <= Cell(Math.Max(a.Z, b.Z) + reach); cz++)
                for (long cx = Cell(Math.Min(a.X, b.X) - reach); cx <= Cell(Math.Max(a.X, b.X) + reach); cx++)
                {
                    long key = Key(cx, cz);
                    if (!index.TryGetValue(key, out List<(int, int)>? list)) index[key] = list = [];
                    list.Add((c, s));
                }
            }
        }
    }

    internal static MapCanyons Empty { get; } = new([]);

    internal IReadOnlyList<Canyon> Canyons => canyons;

    internal bool Any => canyons.Count > 0;

    /// <summary>
    /// The canyon that cuts deepest at a point, if any reaches it: of every canyon segment whose cut reaches the point, the one
    /// whose profile stands lowest there, so where canyons meet the ground follows the union of their cuts.
    /// </summary>
    internal CanyonInfluence? At(double x, double z)
    {
        if (!index.TryGetValue(Key(Cell(x), Cell(z)), out List<(int Canyon, int Segment)>? list)) return null;
        CanyonInfluence? best = null;
        double lowest = double.PositiveInfinity;
        foreach ((int c, int s) in list)
        {
            CanyonPoint a = canyons[c].Points[s], b = canyons[c].Points[s + 1];
            double dx = b.X - a.X, dz = b.Z - a.Z, lengthSquared = (dx * dx) + (dz * dz);
            double t = lengthSquared > 0 ? Math.Clamp((((x - a.X) * dx) + ((z - a.Z) * dz)) / lengthSquared, 0, 1) : 0;
            double distance = Math.Sqrt(Square(x - a.X - (dx * t)) + Square(z - a.Z - (dz * t)));
            CanyonInfluence here = new(distance, a.Floor + ((b.Floor - a.Floor) * t), a.Depth + ((b.Depth - a.Depth) * t),
                a.FloorHalfWidth + ((b.FloorHalfWidth - a.FloorHalfWidth) * t), t < 0.5 ? a.Rock : b.Rock);
            if (here.Depth <= 0 || distance > CanyonProfile.Reach(here)) continue;
            double level = here.Floor + CanyonProfile.Rise(here, distance);
            if (level >= lowest) continue;
            lowest = level;
            best = here;
        }

        return best;
    }

    /// <summary>A sample with the canyon's cut applied (<see cref="CanyonProfile"/>), or the sample as it was where no canyon reaches.</summary>
    internal MapSample Cut(MapSample sample, double x, double z) => At(x, z) is CanyonInfluence canyon ? CanyonProfile.Cut(sample, canyon) : sample;

    private static long Cell(double v) => (long)Math.Floor(v / IndexCell);
    private static long Key(long x, long z) => unchecked((x << 32) ^ (z & 0xFFFF_FFFFL));
    private static double Square(double v) => v * v;
}

/// <summary>
/// A canyon's cross-section (#11227): the height above its floor at a distance from its centreline. The walls climb in
/// steps of the rock's bedding (<see cref="RockDefinition"/>): a step is <see cref="BedsPerStep"/> beds tall, a cliff
/// rising over <see cref="CliffRunPerRise"/> of its height (about 80 degrees) and then a bench as wide as the bedding's
/// contrast allows; massive rock has no benches and stands as one cliff.
/// </summary>
internal static class CanyonProfile
{
    /// <summary>Beds per wall step: a step is a cliff of several beds and the bench of the soft bed under the next.</summary>
    internal const int BedsPerStep = 4;
    /// <summary>A cliff's run over its rise: 0.18 is about 80 degrees, near vertical through dual contouring's 1 m cells.</summary>
    internal const double CliffRunPerRise = 0.18;
    /// <summary>A bench's run over its step's rise, at full bedding contrast.</summary>
    internal const double BenchRunPerRise = 1.2;
    /// <summary>Beyond the rim the apron falls this much a metre, until it meets the ground; where the ground stands above the rim the wall rises on at this steepness.</summary>
    internal const double ApronFall = 0.15, WallBeyondRim = 1 / CliffRunPerRise;
    /// <summary>The least step height, so a thinly bedded rock still makes a step a walker reads as a ledge.</summary>
    internal const double LeastStepMetres = 8;
    /// <summary>On the floor, how much of the walked ground's local relief stays (the river's flats are quiet).</summary>
    private const double FloorDetail = 0.15;

    /// <summary>The step height and the run of one step (cliff and bench) for a rock and depth.</summary>
    internal static (double Step, double Cliff, double Bench) Steps(RockKind rock, double depth)
    {
        RockDefinition kind = RockKinds.Of(rock);
        if (kind.BedMetres <= 0 || kind.BedContrast <= 0) return (depth, depth * CliffRunPerRise, 0);
        double step = Math.Min(depth, Math.Max(LeastStepMetres, kind.BedMetres * BedsPerStep));
        return (step, step * CliffRunPerRise, step * BenchRunPerRise * kind.BedContrast);
    }

    /// <summary>How far from the centreline the walls end and the rim begins.</summary>
    internal static double WallEnd(CanyonInfluence canyon)
    {
        (double step, double cliff, double bench) = Steps(canyon.Rock, canyon.Depth);
        double steps = Math.Ceiling(canyon.Depth / step);
        return canyon.FloorHalfWidth + (steps * cliff) + ((steps - 1) * bench);
    }

    /// <summary>How far from its centreline a canyon point's cut and apron reach.</summary>
    internal static double Reach(CanyonPoint point) => Reach(new CanyonInfluence(0, point.Floor, point.Depth, point.FloorHalfWidth, point.Rock));

    internal static double Reach(CanyonInfluence canyon) => canyon.Depth <= 0 ? 0 : WallEnd(canyon) + (canyon.Depth / ApronFall);

    /// <summary>The profile's height above the floor at a distance from the centreline: steps to the rim, then on up as a wall.</summary>
    internal static double Rise(CanyonInfluence canyon, double distance)
    {
        double across = distance - canyon.FloorHalfWidth;
        if (across <= 0) return 0;
        (double step, double cliff, double bench) = Steps(canyon.Rock, canyon.Depth);
        double end = WallEnd(canyon) - canyon.FloorHalfWidth;
        if (across >= end) return canyon.Depth + ((across - end) * WallBeyondRim);
        double run = cliff + bench;
        int k = (int)Math.Floor(across / run);
        double within = across - (k * run);
        double rise = (k * step) + (within < cliff ? step * WorldMap.Smooth(within / cliff) : step);
        return Math.Min(canyon.Depth, rise);
    }

    /// <summary>
    /// Whether a distance from the centreline falls on a bench: the level top of a step, between the cliff below it and the
    /// cliff above. The floor, the cliffs and the wall rising beyond the rim are not benches.
    /// </summary>
    internal static bool OnBench(CanyonInfluence canyon, double distance)
    {
        double across = distance - canyon.FloorHalfWidth;
        if (across <= 0 || across >= WallEnd(canyon) - canyon.FloorHalfWidth) return false;
        (_, double cliff, double bench) = Steps(canyon.Rock, canyon.Depth);
        if (bench <= 0) return false;
        double run = cliff + bench;
        return across - (Math.Floor(across / run) * run) >= cliff;
    }

    /// <summary>
    /// A sample with a canyon's cut: the ground below the rim follows the profile; beyond it the ground is raised to the
    /// apron falling from the rim (never lowered), and where it stands above the rim the wall goes on up into it.
    /// Cliffs are bare stone with no walked relief. A bench is no rock of its own (#11246), as the floor is not: its level top
    /// takes the ground its climate gives, and the walked ground's slope rule leaves its lips, steep, bare stone. (The rock
    /// sampled before the cut is the eroded valley side's, steep, and would make every bench stone.) The floor is soil, quiet.
    /// </summary>
    internal static MapSample Cut(MapSample sample, CanyonInfluence canyon)
    {
        double wallEnd = WallEnd(canyon);
        double rim = canyon.Floor + canyon.Depth;
        double apron = canyon.Distance < wallEnd ? rim : rim - ((canyon.Distance - wallEnd) * ApronFall);
        double profile = canyon.Floor + Rise(canyon, canyon.Distance);
        double raised = Math.Max(sample.Elevation, apron);
        double ground = Math.Min(raised, profile);
        if (ground == sample.Elevation && canyon.Distance >= wallEnd) return sample;
        if (canyon.Distance <= canyon.FloorHalfWidth)
            return sample with { Elevation = ground, Rock = 0, Detail = sample.Detail * FloorDetail, CanyonDepth = canyon.Depth };
        bool wall = profile < raised;
        return wall
            ? sample with { Elevation = ground, Rock = OnBench(canyon, canyon.Distance) ? 0 : 1, Detail = 0, CanyonDepth = canyon.Depth, CanyonWall = 1 }
            : sample with { Elevation = ground, Detail = sample.Detail * Math.Clamp((canyon.Distance - wallEnd) / (canyon.Depth / ApronFall), 0, 1), CanyonDepth = canyon.Depth };
    }
}
