namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// One point of a canyon's centreline: where its floor stands (metres), how deep it is cut below its rim, how wide its floor
/// is either side, and the rock its walls are. A ruin canyon's point (#11248) also has its <paramref name="Cover"/>: how far
/// below the rim the buried city's old ground lies, the burial fill above it; 0 on a natural canyon.
/// </summary>
internal readonly record struct CanyonPoint(double X, double Z, double Floor, double Depth, double FloorHalfWidth, RockKind Rock, double Cover = 0);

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
    /// A disaster-cut network under a buried Ancient city, filled, then dug out again where its land was raised (#11248;
    /// settled by Patch on the board, 2026-11-29): it follows the old city's pattern, not the drainage (<see cref="RuinCanyonRule"/>).
    /// </summary>
    Ruin,
}

/// <summary>
/// A canyon source's setting (#11227): its name, whether the generator places it, and its strength. A natural canyon's
/// strength is how far its rivers are re-graded into their canyons (1 fully; 0 places none), and its depth follows from the
/// river as it is finally cut. A ruin canyon's is how far its rivers dug the burial fill out (#11248): 1 to the depth the
/// rule asks, 0 leaves the network buried under shallow troughs.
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
        new(CanyonSource.Ruin, "Ruin canyons", Built: true, Strength: 1,
            "A disaster-cut network under a buried Primary city, filled and dug out again where its land was raised, following the city's pattern (RuinCanyonRule)."),
    ];

    internal static CanyonSourceSetting Of(CanyonSource source) => All[(int)source];
}

/// <summary>
/// The canyon whose cut reaches a point: how far its centreline is, and its floor, depth, floor half-width, rock and burial cover
/// there, and the centreline's nearest point (<paramref name="CentreX"/>, <paramref name="CentreZ"/>), which says which side of
/// the canyon the point lies on (<see cref="MapCanyons.Beside"/>).
/// </summary>
internal readonly record struct CanyonInfluence(double Distance, double Floor, double Depth, double FloorHalfWidth, RockKind Rock, double Cover = 0,
    double CentreX = 0, double CentreZ = 0, int Canyon = -1);

/// <summary>
/// The canyons of a continent (#11227), resolved per point after the region tiles, as the rivers are: the layer the
/// walked ground, the far ground and the atlas all read, so a canyon is one fact everywhere. A canyon follows a reach
/// of the walked drainage, so its river runs along its floor by construction and nothing is rerouted.
/// <para>
/// Its cross-section (<see cref="CanyonProfile"/>): a level floor about the river, then walls that climb to the rim through
/// the beds of the rock (<see cref="CanyonStrata"/>, #11288): talus at the foot, hard beds as near-vertical cliffs, soft beds
/// as steep slopes with a ledge under them, each bed's set-back wandering along the canyon. Beyond the rim
/// the valley the region tiles eroded is filled to an apron falling gently away from it, so the land runs level to the edge
/// instead of sloping into the canyon; where the ground stands higher than the rim, the wall goes on up into it. Walls are
/// bare stone with no walked noise, so dual contouring meets a clean step.
/// </para>
/// <para>
/// A canyon is cut down, never built up: on each side its rim stands no higher than the land beside it there, the ground
/// just past its reach on that side (<see cref="Beside"/>). The fill only makes the eroded valley level with that land, so the
/// canyon is a furrow sunk into the land, with no ridge or berm along it, and it is as deep on each side as that side's land
/// stands above its floor.
/// </para>
/// </summary>
internal sealed class MapCanyons
{
    /// <summary>The spatial index's cell, metres.</summary>
    private const double IndexCell = 512;
    /// <summary>The land beside a canyon is read this far past its reach, clear of its apron.</summary>
    internal const double BesideMarginMetres = 50;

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
                a.FloorHalfWidth + ((b.FloorHalfWidth - a.FloorHalfWidth) * t), t < 0.5 ? a.Rock : b.Rock, a.Cover + ((b.Cover - a.Cover) * t),
                a.X + (dx * t), a.Z + (dz * t), c);
            if (here.Depth <= 0 || distance > CanyonProfile.Reach(here)) continue;
            double level = here.Floor + CanyonProfile.Rise(here, distance);
            if (level >= lowest) continue;
            lowest = level;
            best = here;
        }

        return best;
    }

    /// <summary>
    /// The canyon whose centreline passes nearest a point within <paramref name="radius"/> (#11249: a cave system's base level
    /// where its rock meets a canyon), with the floor and depth at that nearest centreline point; null where none does.
    /// </summary>
    internal CanyonInfluence? Nearest(double x, double z, double radius)
    {
        CanyonInfluence? best = null;
        HashSet<(int, int)> seen = [];
        for (long cz = Cell(z - radius); cz <= Cell(z + radius); cz++)
        for (long cx = Cell(x - radius); cx <= Cell(x + radius); cx++)
        {
            if (!index.TryGetValue(Key(cx, cz), out List<(int Canyon, int Segment)>? list)) continue;
            foreach ((int c, int s) in list)
            {
                if (!seen.Add((c, s))) continue;
                CanyonPoint a = canyons[c].Points[s], b = canyons[c].Points[s + 1];
                double dx = b.X - a.X, dz = b.Z - a.Z, lengthSquared = (dx * dx) + (dz * dz);
                double t = lengthSquared > 0 ? Math.Clamp((((x - a.X) * dx) + ((z - a.Z) * dz)) / lengthSquared, 0, 1) : 0;
                double distance = Math.Sqrt(Square(x - a.X - (dx * t)) + Square(z - a.Z - (dz * t)));
                double depth = a.Depth + ((b.Depth - a.Depth) * t);
                if (depth <= 0 || distance > radius || (best is CanyonInfluence known && known.Distance <= distance)) continue;
                best = new CanyonInfluence(distance, a.Floor + ((b.Floor - a.Floor) * t), depth, a.FloorHalfWidth + ((b.FloorHalfWidth - a.FloorHalfWidth) * t),
                    t < 0.5 ? a.Rock : b.Rock, a.Cover + ((b.Cover - a.Cover) * t), a.X + (dx * t), a.Z + (dz * t), c);
            }
        }

        return best;
    }

    /// <summary>
    /// The canyon at a point with its depth there no more than the land beside it allows (<see cref="Beside"/>), as the ground
    /// is cut: what anything placed against the walked walls and rims should read.
    /// </summary>
    internal CanyonInfluence? At(double x, double z, Func<double, double, double> landAt) =>
        At(x, z) is CanyonInfluence canyon ? Beside(canyon, x, z, landAt) : null;

    /// <summary>
    /// A sample with the canyon's cut applied (<see cref="CanyonProfile"/>), its rim held to the land beside it as
    /// <paramref name="landAt"/> (the reader's own ground, before canyons) has it, or the sample as it was where no canyon reaches.
    /// </summary>
    internal MapSample Cut(MapSample sample, double x, double z, Func<double, double, double> landAt) =>
        At(x, z, landAt) is CanyonInfluence canyon ? CanyonProfile.Cut(sample, canyon) : sample;

    /// <summary>
    /// A canyon held to the land beside it: on the side of the centreline a point lies on, the canyon's rim stands no higher
    /// than the ground (as <paramref name="landAt"/> has it, before canyons) <see cref="BesideMarginMetres"/> past the canyon's
    /// reach, straight out from the centreline through the point. So the cut never raises the ground above the land beside
    /// it, only levels the eroded valley with it, and a canyon is as deep on each side as its land stands above the floor. A
    /// ruin canyon loses the depth from its burial fill, so its city's old ground stays where it lay. Points on the floor,
    /// which has no side, keep the canyon's depth; so does a side whose land lies off the map (<see cref="double.NaN"/>).
    /// </summary>
    internal static CanyonInfluence Beside(CanyonInfluence canyon, double x, double z, Func<double, double, double> landAt)
    {
        if (canyon.Distance <= canyon.FloorHalfWidth || canyon.Depth <= 0) return canyon;
        double outward = (CanyonProfile.Reach(canyon) + BesideMarginMetres) / canyon.Distance;
        double land = landAt(canyon.CentreX + ((x - canyon.CentreX) * outward), canyon.CentreZ + ((z - canyon.CentreZ) * outward));
        if (double.IsNaN(land)) return canyon;
        double depth = Math.Clamp(land - canyon.Floor, 0, canyon.Depth);
        if (depth >= canyon.Depth) return canyon;
        return canyon with { Depth = depth, Cover = Math.Max(0, canyon.Cover - (canyon.Depth - depth)) };
    }

    private static long Cell(double v) => (long)Math.Floor(v / IndexCell);
    private static long Key(long x, long z) => unchecked((x << 32) ^ (z & 0xFFFF_FFFFL));
    private static double Square(double v) => v * v;
}

/// <summary>
/// A canyon's cross-section (#11227): the height above its floor at a distance from its centreline. The walls climb through
/// the beds the canyon cuts (#11288, <see cref="CanyonStrata"/>), laid by the world's height, so both walls show the same
/// beds at the same heights: a talus slope at the foot, then each hard bed a cliff rising over <see cref="CliffRunPerRise"/>
/// of its height (about 80 degrees) and each soft bed a steep slope, with a ledge on the hard bed under it. Hard beds over
/// hard beds stand as one tall cliff. How far each soft bed and ledge reach back wanders along the canyon, so ledges widen,
/// pinch and break rather than running parallel to the river; the bedding's contrast (<see cref="RockDefinition"/>) scales
/// them, and massive rock stands as one cliff.
/// </summary>
internal static class CanyonProfile
{
    /// <summary>A cliff's run over its rise: 0.18 is about 80 degrees, near vertical through dual contouring's 1 m cells.</summary>
    internal const double CliffRunPerRise = 0.18;
    /// <summary>Beyond the rim the apron falls this much a metre, until it meets the ground; where the ground stands above the rim the wall rises on at this steepness.</summary>
    internal const double ApronFall = 0.15, WallBeyondRim = 1 / CliffRunPerRise;
    /// <summary>A canyon this deep or shallower is one climbable ledge to a walker (CrossingDistribution).</summary>
    internal const double LeastStepMetres = 8;

    /// <summary>Whether a canyon at a point is too deep to climb on its floor, and the point lies within its walls (#11247).</summary>
    internal static bool WithinDeepCanyon(in CanyonInfluence canyon) =>
        canyon.Depth > LeastStepMetres && canyon.Distance < WallEnd(canyon);
    /// <summary>The talus at a wall's foot: this share of the wall's height, at most this tall, at this run per rise (about 34 degrees).</summary>
    internal const double TalusShare = 0.05, TalusMostMetres = 10, TalusRunPerRise = 1.5;
    /// <summary>A soft bed's slope, run per rise, from the least to the least plus the spread (about 66 to 42 degrees), by the bed.</summary>
    internal const double SoftRunLeast = 0.45, SoftRunSpread = 0.65;
    /// <summary>A ledge on a hard bed under a soft one: this share of the hard bed's thickness, kept within these widths, at full contrast.</summary>
    internal const double LedgeShare = 0.4, LedgeLeastMetres = 2, LedgeMostMetres = 16;
    /// <summary>The bedding contrast the ledges and slopes are measured at (sandstone's).</summary>
    private const double FullContrast = 0.6;
    /// <summary>Along the canyon each bed's slope and ledge wander by a noise this many metres across.</summary>
    private const int WanderScale = 160;
    /// <summary>The wander: a soft bed's run scales from the least by up to the spread; a ledge is gone below the gap and widens to the most above it.</summary>
    private const double SlopeWanderLeast = 0.6, SlopeWanderSpread = 0.8, LedgeGap = 0.3, LedgeWanderMost = 1.6;
    /// <summary>On the floor, how much of the walked ground's local relief stays (the river's flats are quiet).</summary>
    private const double FloorDetail = 0.15;
    /// <summary>A ruin canyon's old ground (#11248): the band of pavement and foundations it shows in its walls, this tall.</summary>
    internal const double MasonryMetres = 5;
    /// <summary>
    /// A ruin canyon's burial fill: bands about this tall, each a slope of this run over its rise (about 60 degrees, softer
    /// than rock) and a narrow bench about this wide. Each band's height and bench vary by these shares of them, by the band
    /// (#11288), so the fill does not read as a regular staircase.
    /// </summary>
    internal const double FillBandMetres = 6, FillRunPerRise = 0.58, FillBenchMetres = 1.5, FillBandSpread = 0.45, FillBenchSpread = 0.8;
    private const int FillSalt = 11289;
    /// <summary>The wall layers a ruin canyon shows (<see cref="Layer"/>): the masonry band, then the fill bands from this up.</summary>
    internal const int MasonryLayer = 1, FirstFillLayer = 2;

    /// <summary>How far from the centreline the walls end and the rim begins.</summary>
    internal static double WallEnd(CanyonInfluence canyon)
    {
        if (canyon.Cover <= 0) return canyon.FloorHalfWidth + RockRun(canyon, canyon.Depth);
        RuinWall wall = Ruin(canyon);
        return canyon.FloorHalfWidth + RockRun(canyon, wall.Rock) + (wall.Masonry * CliffRunPerRise) + FillRun(wall.Fill);
    }

    /// <summary>
    /// A ruin canyon's wall (#11248), floor to rim: the country rock the disaster cut, then the city's old ground as a band
    /// of masonry, then the burial fill. Dry fissures are half-filled, so their rock part is short or none.
    /// </summary>
    internal readonly record struct RuinWall(double Rock, double Masonry, double Fill);

    internal static RuinWall Ruin(CanyonInfluence canyon)
    {
        double cover = Math.Clamp(canyon.Cover, 0, canyon.Depth), masonry = Math.Min(MasonryMetres, cover);
        return new(canyon.Depth - cover, masonry, cover - masonry);
    }

    /// <summary>
    /// What a ruin canyon's wall shows at a height above its floor (#11248): 0 the country rock (or a natural canyon's wall),
    /// <see cref="MasonryLayer"/> the old ground's masonry band, and from <see cref="FirstFillLayer"/> up one layer per fill band.
    /// </summary>
    internal static int Layer(CanyonInfluence canyon, double aboveFloor)
    {
        if (canyon.Cover <= 0) return 0;
        RuinWall wall = Ruin(canyon);
        if (aboveFloor < wall.Rock) return 0;
        if (aboveFloor < wall.Rock + wall.Masonry) return MasonryLayer;
        double above = aboveFloor - wall.Rock - wall.Masonry, bottom = 0;
        for (int band = 0; ; band++)
        {
            bottom += FillBand(band);
            if (above < bottom) return FirstFillLayer + band;
        }
    }

    /// <summary>How far from the centreline a ruin canyon's masonry band begins (#11248): its floor, then its rock wall's run.</summary>
    internal static double BandFoot(CanyonInfluence canyon) => canyon.FloorHalfWidth + RockRun(canyon, Ruin(canyon).Rock);

    /// <summary>
    /// The longest run a rock wall of a depth over this canyon's floor can take (#11288), with every bed's wander at its
    /// widest: where the walls end and the rim begins wherever along the canyon. A wall that ends sooner leaves the rim level
    /// out to here.
    /// </summary>
    private static double RockRun(CanyonInfluence canyon, double depth) => depth <= 0 ? 0 : WidestRun(canyon, depth);

    /// <summary>
    /// Each rock kind's widest walk, summed bed by bed over the tabled beds (#11288): before each bed, the run of every bed
    /// below it and the ledges under them, so the widest run between two heights is two lookups. The underground plan asks
    /// where a canyon's walls end at every few metres of a box's footprint.
    /// </summary>
    private static readonly (double[] Before, double[] Rate, double[] LedgesBefore)[] Widest = [.. RockKinds.All.Select(kind => WidestTable(kind.BedContrast / FullContrast))];

    private static (double[] Before, double[] Rate, double[] LedgesBefore) WidestTable(double contrast)
    {
        CanyonStrata.Bed[] beds = CanyonStrata.TabledBeds;
        double[] before = new double[beds.Length + 1], rate = new double[beds.Length], ledges = new double[beds.Length + 1];
        for (int i = 0; i < beds.Length; i++)
        {
            bool hard = beds[i].Hard || contrast <= 0;
            rate[i] = hard ? CliffRunPerRise
                : Math.Max(CliffRunPerRise, (SoftRunLeast + (SoftRunSpread * beds[i].Slope)) * contrast) * (SlopeWanderLeast + SlopeWanderSpread);
            double ledge = !hard && i > 0 && (beds[i - 1].Hard || contrast <= 0)
                ? Math.Clamp(LedgeShare * beds[i - 1].Thickness, LedgeLeastMetres, LedgeMostMetres) * contrast * LedgeWanderMost : 0;
            before[i + 1] = before[i] + (rate[i] * beds[i].Thickness);
            ledges[i + 1] = ledges[i] + ledge;
        }

        return (before, rate, ledges);
    }

    /// <summary>The widest walk's run walked bed by bed, for the checks to hold the tables to.</summary>
    internal static double WidestRunWalked(CanyonInfluence canyon, double depth) => Walk(canyon, depth, double.PositiveInfinity, widest: true).Rise;

    /// <summary>The widest walk's run by the tables, for the checks.</summary>
    internal static double WidestRunTabled(CanyonInfluence canyon, double depth) => WidestRun(canyon, depth);

    /// <summary>The widest walk's run (as <see cref="Walk"/> with every wander at its widest), by the tables where the wall lies on them.</summary>
    private static double WidestRun(CanyonInfluence canyon, double depth)
    {
        double talus = Math.Min(TalusMostMetres, depth * TalusShare), low = canyon.Floor + talus, rim = canyon.Floor + depth;
        int first = CanyonStrata.TabledAt(low), last = CanyonStrata.TabledAt(rim);
        if (first < 0 || last < 0 || !double.IsFinite(low) || !double.IsFinite(rim)) return Walk(canyon, depth, double.PositiveInfinity, widest: true).Rise;
        // The rim at a bed's very bottom belongs to the bed below, as the walk takes it.
        CanyonStrata.Bed[] beds = CanyonStrata.TabledBeds;
        if (last > first && rim <= beds[last].Bottom) last--;
        (double[] before, double[] rate, double[] ledges) = Widest[(int)canyon.Rock];
        double run = talus * TalusRunPerRise;
        if (first == last) return run + (rate[first] * (rim - low));
        run += rate[first] * (beds[first].Top - low);
        run += before[last] - before[first + 1];
        run += rate[last] * (rim - beds[last].Bottom);
        // The ledges under the beds from the second walked to the last (ledges[i + 1] holds bed i's and those below).
        return run + ledges[last + 1] - ledges[first + 1];
    }

    /// <summary>A rock wall's height a distance out from its foot (#11288): through its beds, at most its depth.</summary>
    private static double RockRise(CanyonInfluence canyon, double depth, double across) => depth <= 0 ? 0 : Walk(canyon, depth, across, widest: false).Rise;

    /// <summary>
    /// Walks a rock wall of a depth out from its foot to <paramref name="across"/> (#11288): its height there and whether that
    /// is a ledge. With no end to the walk (positive infinity) it gives the wall's whole run as the Rise instead.
    /// <paramref name="widest"/> takes every bed's wander at its widest (the bound the walls never pass).
    /// </summary>
    private static (double Rise, bool Ledge) Walk(CanyonInfluence canyon, double depth, double across, bool widest)
    {
        bool toEnd = double.IsPositiveInfinity(across);
        if (!double.IsFinite(canyon.Floor) || !double.IsFinite(depth)) return (toEnd ? 0 : depth, false);
        double contrast = RockKinds.Of(canyon.Rock).BedContrast / FullContrast;
        double talus = Math.Min(TalusMostMetres, depth * TalusShare), x = talus * TalusRunPerRise, y = talus;
        if (!toEnd && across < x) return (talus * across / x, false);
        CanyonStrata.Bed? below = null;
        double rim = canyon.Floor + depth;
        for (int formation = CanyonStrata.FormationAt(canyon.Floor + y); formation <= CanyonStrata.FormationAt(rim); formation++)
        foreach (CanyonStrata.Bed bed in CanyonStrata.Formation(formation))
        {
            if (bed.Top <= canyon.Floor + y || bed.Bottom >= rim) continue;
            double rise = Math.Min(bed.Top, canyon.Floor + depth) - Math.Max(bed.Bottom, canyon.Floor + y);
            if (rise <= 0) continue;
            bool hard = bed.Hard || contrast <= 0;
            double run = rise * CliffRunPerRise;
            if (!hard)
            {
                // A ledge on the hard bed under a soft one, then the soft bed's slope; both wander along the canyon.
                double wander = widest ? 1 : Wander(canyon, bed);
                if (below is CanyonStrata.Bed hardBelow)
                {
                    double ledge = Math.Clamp(LedgeShare * hardBelow.Thickness, LedgeLeastMetres, LedgeMostMetres) * contrast
                        * (widest ? LedgeWanderMost : wander < LedgeGap ? 0 : (wander - LedgeGap) / (1 - LedgeGap) * LedgeWanderMost);
                    if (!toEnd && across < x + ledge) return (y, true);
                    x += ledge;
                }

                double soft = SoftRunLeast + (SoftRunSpread * bed.Slope);
                run = rise * Math.Max(CliffRunPerRise, soft * contrast) * (SlopeWanderLeast + (SlopeWanderSpread * (widest ? 1 : wander)));
            }

            if (!toEnd && across < x + run) return (y + (rise * (across - x) / run), false);
            x += run;
            y += rise;
            below = hard ? bed : null;
        }

        return toEnd ? (x, false) : (depth, false);
    }

    /// <summary>How far a bed wanders back at a canyon's point (0 to 1): a noise along the canyon, its own per bed.</summary>
    private static double Wander(CanyonInfluence canyon, CanyonStrata.Bed bed) =>
        MapNoise.Value(bed.WanderSeed, canyon.CentreX, canyon.CentreZ, WanderScale);

    /// <summary>The run of a fill slope of a height: its bands, each a slope and a narrow bench but the last.</summary>
    private static double FillRun(double fill)
    {
        double run = fill * FillRunPerRise, bottom = 0;
        for (int band = 0; fill > 0; band++)
        {
            bottom += FillBand(band);
            if (bottom >= fill) break;
            run += FillBench(band);
        }

        return run;
    }

    /// <summary>A fill band's height (#11288): about <see cref="FillBandMetres"/>, varied by the band.</summary>
    private static double FillBand(int band) =>
        FillBandMetres * (1 + (FillBandSpread * ((2 * CanyonStrata.Hash(band, 0, FillSalt)) - 1)));

    /// <summary>The bench on a fill band's top (#11288): about <see cref="FillBenchMetres"/>, varied by the band.</summary>
    private static double FillBench(int band) =>
        FillBenchMetres * (1 + (FillBenchSpread * ((2 * CanyonStrata.Hash(band, 1, FillSalt)) - 1)));

    /// <summary>How far from its centreline a canyon point's cut and apron reach.</summary>
    internal static double Reach(CanyonPoint point) => Reach(new CanyonInfluence(0, point.Floor, point.Depth, point.FloorHalfWidth, point.Rock, point.Cover));

    internal static double Reach(CanyonInfluence canyon) => canyon.Depth <= 0 ? 0 : WallEnd(canyon) + (canyon.Depth / ApronFall);

    /// <summary>The profile's height above the floor at a distance from the centreline: steps to the rim, then on up as a wall.</summary>
    internal static double Rise(CanyonInfluence canyon, double distance)
    {
        double across = distance - canyon.FloorHalfWidth;
        if (across <= 0) return 0;
        double end = WallEnd(canyon) - canyon.FloorHalfWidth;
        if (across >= end) return canyon.Depth + ((across - end) * WallBeyondRim);
        if (canyon.Cover <= 0) return RockRise(canyon, canyon.Depth, across);
        RuinWall wall = Ruin(canyon);
        double rockRun = RockRun(canyon, wall.Rock);
        if (across < rockRun) return RockRise(canyon, wall.Rock, across);
        across -= rockRun;
        double masonryRun = wall.Masonry * CliffRunPerRise;
        if (across < masonryRun) return wall.Rock + (wall.Masonry * WorldMap.Smooth(across / masonryRun));
        across -= masonryRun;
        double rise = wall.Rock + wall.Masonry;
        for (int band = 0; ; band++)
        {
            double height = FillBand(band), slope = height * FillRunPerRise;
            if (across < slope) return Math.Min(canyon.Depth, rise + (height * WorldMap.Smooth(across / slope)));
            across -= slope;
            rise += height;
            if (rise >= canyon.Depth) return canyon.Depth;
            double bench = FillBench(band);
            if (across < bench) return Math.Min(canyon.Depth, rise);
            across -= bench;
        }
    }

    /// <summary>
    /// Whether a distance from the centreline falls on a bench: a ledge's level top, on a hard bed under a soft one (#11288).
    /// The floor, the talus, the cliffs, the slopes and the wall rising beyond the rim are not benches.
    /// </summary>
    internal static bool OnBench(CanyonInfluence canyon, double distance)
    {
        double across = distance - canyon.FloorHalfWidth;
        if (across <= 0 || across >= WallEnd(canyon) - canyon.FloorHalfWidth) return false;
        // A ruin canyon's benches are its rock's, below the old ground (#11248); its masonry band and fill have none of their own.
        double rockDepth = canyon.Cover > 0 ? Ruin(canyon).Rock : canyon.Depth;
        if (rockDepth <= 0 || (canyon.Cover > 0 && across >= RockRun(canyon, rockDepth))) return false;
        return Walk(canyon, rockDepth, across, widest: false).Ledge;
    }

    /// <summary>
    /// A sample with a canyon's cut: the ground below the rim follows the profile; beyond it the ground is raised to the
    /// apron falling from the rim (never lowered), and where it stands above the rim the wall goes on up into it. The canyon
    /// comes held to the land beside it (<see cref="MapCanyons.Beside"/>), so the apron only levels the valley with that land.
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
            ? sample with { Elevation = ground, Rock = OnBench(canyon, canyon.Distance) ? 0 : 1, Detail = 0, CanyonDepth = canyon.Depth, CanyonWall = 1, RuinLayer = Layer(canyon, ground - canyon.Floor), CanyonRock = canyon.Rock }
            : sample with { Elevation = ground, Detail = sample.Detail * Math.Clamp((canyon.Distance - wallEnd) / (canyon.Depth / ApronFall), 0, 1), CanyonDepth = canyon.Depth };
    }
}
