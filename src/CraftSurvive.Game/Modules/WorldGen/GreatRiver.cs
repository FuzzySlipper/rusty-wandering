using System.Runtime.CompilerServices;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The great central river a design asks for (#11426; Patch 2026-12-06, board thread den-01M9270JZFYWH1DADH6P3Y4BWY): one trunk
/// river draining a large share of the interior through a broad, low valley to an estuary on the coast, which settlement grows
/// along. The design draws its course as waypoints from head to mouth, each with how far the seed may move it; the seed also
/// sets the course's wander between them, the width of the catchment on either side and the estuary's size. Its existence
/// and rough scale are the design's, its course the seed's.
/// <para>
/// It shapes the starting relief, not the rivers: a broad basin about the course takes a share of the plain's uplift, and a
/// flat valley floor along it takes nearly all of it and softer rock lies there, so erosion gathers the tributaries from
/// either side into one trunk on a wide, gentle floodplain. At the mouth the sea runs inland as a funnel, an estuary.
/// Positions and widths are map units (-1 to 1 across the map), as the rest of the design.
/// </para>
/// </summary>
internal sealed record DesignGreatRiver
{
    public string Name { get; init; } = "The great river";

    /// <summary>
    /// The courses the river may take, one drawn by the seed. Each is waypoints from head to mouth as [x, z, wander]: the seed
    /// moves each within its wander (map units), keeping it clear of the ranges, peaks and height areas. The last is the
    /// mouth: moved along the coast and set on the drawn outline.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<double[]>> Courses { get; init; } = [];

    /// <summary>The basin's half-width either side of the course (map units), before the seed varies each side.</summary>
    public double BasinHalfWidth { get; init; } = 0.12;

    /// <summary>The share of the plain's uplift the basin takes at the course, easing out across its half-width.</summary>
    public double BasinLift { get; init; } = -0.5;

    /// <summary>
    /// How far the starting relief across the basin is drawn down toward the floor's level, at the course (a share, easing out
    /// with the basin): the basin tilts toward the trunk from the start, so its streams find the trunk rather than the
    /// nearest coast.
    /// </summary>
    public double BasinDraw { get; init; } = 0.5;

    /// <summary>How much the seed varies each side's basin half-width (a share either way), so the catchment's shape varies.</summary>
    public double BasinVary { get; init; } = 0.25;

    /// <summary>The flat valley floor's half-width (map units): whole across most of it, easing out at its edge.</summary>
    public double FloorHalfWidth { get; init; } = 0.02;

    /// <summary>The share of the plain's uplift the floor takes, on top of the basin's.</summary>
    public double FloorLift { get; init; } = -0.6;

    /// <summary>
    /// How steeply the floor climbs from the mouth, as a share of the land's own rise inland: the starting relief lays the
    /// floor this low, so the trunk has one way down from its head and the head's country drains along it rather than over
    /// the nearest low shoulder.
    /// </summary>
    public double FloorRise { get; init; } = 0.05;

    /// <summary>
    /// The deepest the walked trunk may lie below its floor (m), where valley incision would cut a bigger river deeper: a
    /// great river runs across its floodplain, not down a valley cut into it.
    /// </summary>
    public double FloodplainDepth { get; init; } = 3;

    /// <summary>How much softer the floor's rock is (0 to 1): river sediment, which erosion spreads flat.</summary>
    public double SoftRock { get; init; } = 0.3;

    /// <summary>The course's wander between its waypoints: its amplitude and wavelength along the course (map units).</summary>
    public double Wander { get; init; } = 0.025;

    public double WanderWavelength { get; init; } = 0.25;

    /// <summary>The estuary: its half-width at the drawn coast and how far inland it runs (map units), each varied by the seed by <see cref="EstuaryVary"/>.</summary>
    public double EstuaryHalfWidth { get; init; } = 0.012;

    public double EstuaryLength { get; init; } = 0.05;

    public double EstuaryVary { get; init; } = 0.4;

    /// <summary>How far the course keeps outside a range's half-width or a peak's radius (map units).</summary>
    public double Clearance { get; init; } = 0.01;

    /// <summary>
    /// The trunk's meanders across its floor (#11435): how far its channel swings either side of the course, as a share of the
    /// floor's half-width; none at 0. The channel is laid into the drainage's floor, so the trunk itself winds across it.
    /// </summary>
    public double MeanderAmplitude { get; init; }

    /// <summary>A meander's wavelength along the course (map units), varied a little along it by the seed.</summary>
    public double MeanderWavelength { get; init; } = 0.04;

    /// <summary>The share of the course from its head where the meanders come in; they are whole a tenth of the course on.</summary>
    public double MeanderFrom { get; init; } = 0.3;

    /// <summary>
    /// How far the floor stands above the meandering channel (m), more than <see cref="FloodplainDepth"/>: the channel keeps the
    /// floor's lowest and the floor about it is raised this far above it, so the trunk has one low line to take.
    /// </summary>
    public double ChannelDepth { get; init; } = 4;

    /// <summary>The channel's half-width on the drainage lattice (m), across which the floor eases down into it.</summary>
    public double ChannelHalfWidthMetres { get; init; } = 300;

    internal void Validate(ContinentDesign design)
    {
        if (Courses.Count == 0 || Courses.Any(course => course.Count < 2 || course.Any(point => point.Length < 3 || point[2] < 0)))
            throw new InvalidDataException($"Great river '{Name}' needs one or more courses of two or more [x, z, wander] waypoints.");
        if (BasinHalfWidth <= FloorHalfWidth || FloorHalfWidth <= 0) throw new InvalidDataException($"Great river '{Name}' needs a floor narrower than its basin.");
        if (BasinLift is < -1 or > 0 || FloorLift is < -1 or > 0) throw new InvalidDataException($"Great river '{Name}' lowers the land: its lifts are from -1 to 0.");
        if (BasinDraw is < 0 or > 1) throw new InvalidDataException($"Great river '{Name}' draws its basin down by a share from 0 to 1.");
        if (BasinVary is < 0 or >= 1 || EstuaryVary is < 0 or >= 1) throw new InvalidDataException($"Great river '{Name}' varies its widths by a share under 1.");
        if (MeanderAmplitude is < 0 or > 0.8 || MeanderWavelength <= 0 || MeanderFrom is < 0 or > 1 || ChannelHalfWidthMetres <= 0
            || (MeanderAmplitude > 0 && ChannelDepth <= FloodplainDepth))
            throw new InvalidDataException($"Great river '{Name}' meanders by a share of its floor from 0 to 0.8, over a positive wavelength, in a channel its floor stands above by more than its floodplain depth.");
        // The course as drawn must keep clear of what it may not cross; the seed only moves it to where it still does.
        for (int c = 0; c < Courses.Count; c++)
            for (int k = 0; k < Courses[c].Count; k++)
                if (GreatRiverCourse.Blocked(design, this, Courses[c][k][0], Courses[c][k][1]))
                    throw new InvalidDataException($"Great river '{Name}': course {c}'s waypoint {k} lies on a range, peak or height area.");
    }
}

/// <summary>A great river's course as one seed resolves it (#11426): the polyline from head to mouth and what it does about it.</summary>
internal sealed class GreatRiverCourse
{
    /// <summary>The densified course's step (map units), about 1.4 km on the default continent.</summary>
    private const double Step = 0.005;

    /// <summary>A waypoint is drawn this many times before it stays where the design put it.</summary>
    private const int WaypointTries = 24;

    /// <summary>A height area weighs at least this where the course may not go.</summary>
    private const double AreaBlock = 0.3;

    /// <summary>The wander fades in and out over this share of the course at each end, so head and mouth stay where drawn.</summary>
    private const double WanderFade = 0.08;

    /// <summary>The floor's weight is whole within this share of its half-width.</summary>
    private const double FloorCore = 0.7;

    /// <summary>No closed salt basin is carved where the basin weighs at least this: that country drains to the river.</summary>
    internal const double ClosedBasinWeight = 0.5;

    /// <summary>The estuary is no wider than this many times its half-width, however far seaward the coast resolves.</summary>
    private const double EstuaryWidest = 1.5;

    /// <summary>The estuary is drawn along the last this share of the course, nearest the mouth.</summary>
    private const double EstuaryShare = 0.25;

    private const ulong CourseSalt = 0x5DEECE66D1F3A7B9UL;
    private const ulong WanderSalt = 0x7C3A91E58B24F60DUL;
    private const ulong ShapeSalt = 0x9E6C63D0676A9A99UL;
    private const ulong MeanderSalt = 0x3C6EF372FE94F82BUL;

    /// <summary>The meandering channel is laid at this share of the course's step.</summary>
    private const int ChannelSubsteps = 4;

    /// <summary>The meanders come in, and ease out before the estuary, over this share of the course and this many estuary lengths.</summary>
    private const double MeanderRamp = 0.1, MeanderEstuaryEase = 1;

    /// <summary>How far the seed sways a meander's phase (radians), over three wavelengths, so the loops are not all alike.</summary>
    private const double MeanderSway = 1.5, MeanderSwayWavelengths = 3;

    private static readonly ConditionalWeakTable<DesignGreatRiver, Dictionary<ulong, GreatRiverCourse>> Resolved = [];

    internal DesignGreatRiver River { get; }

    /// <summary>The course from head to mouth (map units), its last point on the drawn coast.</summary>
    internal IReadOnlyList<(double X, double Z)> Points { get; }

    /// <summary>Which of the design's courses the seed drew.</summary>
    internal int Choice { get; }

    /// <summary>The waypoints as the seed moved them, mouth last.</summary>
    internal IReadOnlyList<(double X, double Z)> Waypoints { get; }

    /// <summary>The basin's half-width on the course's left (looking downstream) and right (map units).</summary>
    internal double LeftHalfWidth { get; }

    internal double RightHalfWidth { get; }

    internal double EstuaryHalfWidth { get; }

    internal double EstuaryLength { get; }

    /// <summary>The course's length (map units).</summary>
    internal double Length { get; }

    private readonly double[] along;

    /// <summary>
    /// The trunk's channel across its floor (#11435), map units, head to mouth: the course swung either side in meanders on its
    /// lower course, easing back to it before the estuary; the course itself up to its mouth where the design asks for none.
    /// </summary>
    internal IReadOnlyList<(double X, double Z)> Channel { get; }

    /// <summary>Whether the channel meanders: the design asks for it.</summary>
    internal bool Meanders => River.MeanderAmplitude > 0;

    /// <summary>How far a point (map units) stands from the meandering channel (map units).</summary>
    internal double ChannelDistance(double u, double v)
    {
        double best = double.PositiveInfinity;
        for (int k = 1; k < Channel.Count; k++)
        {
            (double X, double Z) a = Channel[k - 1], b = Channel[k];
            double ex = b.X - a.X, ez = b.Z - a.Z, lengthSquared = (ex * ex) + (ez * ez);
            double t = lengthSquared > 0 ? Math.Clamp((((u - a.X) * ex) + ((v - a.Z) * ez)) / lengthSquared, 0, 1) : 0;
            best = Math.Min(best, Square(u - a.X - (ex * t)) + Square(v - a.Z - (ez * t)));
        }

        return Math.Sqrt(best);
    }

    private GreatRiverCourse(DesignGreatRiver river, int choice, IReadOnlyList<(double X, double Z)> waypoints, IReadOnlyList<(double X, double Z)> points,
        double left, double right, double estuaryHalfWidth, double estuaryLength, IReadOnlyList<(double X, double Z)> channel)
    {
        Channel = channel;
        River = river;
        Choice = choice;
        Waypoints = waypoints;
        Points = points;
        (LeftHalfWidth, RightHalfWidth) = (left, right);
        (EstuaryHalfWidth, EstuaryLength) = (estuaryHalfWidth, estuaryLength);
        along = new double[points.Count];
        for (int k = 1; k < points.Count; k++)
            along[k] = along[k - 1] + Math.Sqrt(Square(points[k].X - points[k - 1].X) + Square(points[k].Z - points[k - 1].Z));
        Length = along[^1];
    }

    /// <summary>The course a design's great river takes on a seed; none where the design asks for no great river.</summary>
    internal static GreatRiverCourse? For(ContinentDesign? design, ulong seed)
    {
        if (design?.GreatRiver is not DesignGreatRiver river) return null;
        Dictionary<ulong, GreatRiverCourse> bySeed = Resolved.GetValue(river, _ => []);
        lock (bySeed)
        {
            if (!bySeed.TryGetValue(seed, out GreatRiverCourse? course)) bySeed[seed] = course = Resolve(design, river, seed);
            return course;
        }
    }

    /// <summary>Whether the course may not pass a point: on a range (within its half-width and the clearance), a peak or a height area.</summary>
    internal static bool Blocked(ContinentDesign design, DesignGreatRiver river, double u, double v)
    {
        foreach (DesignBelt belt in design.Belts)
            if (belt.Nearest(u, v).Distance < belt.HalfWidth + river.Clearance) return true;
        foreach (DesignPeak peak in design.Peaks)
            if (Math.Sqrt(Square(u - peak.At[0]) + Square(v - peak.At[1])) < peak.Radius + river.Clearance) return true;
        return design.Areas.Any(area => area.Height is not null && area.Weight(u, v) >= AreaBlock);
    }

    private static GreatRiverCourse Resolve(ContinentDesign design, DesignGreatRiver river, ulong seed)
    {
        ulong courseSeed = seed ^ CourseSalt;
        int choice = Math.Min(river.Courses.Count - 1, (int)(MapNoise.Unit(seed ^ ShapeSalt, 1, 0) * river.Courses.Count));
        IReadOnlyList<double[]> course = river.Courses[choice];
        List<(double X, double Z)> waypoints = [];
        for (int k = 0; k < course.Count; k++)
        {
            double[] drawn = course[k];
            (double X, double Z) at = (drawn[0], drawn[1]);
            for (int attempt = 0; attempt < WaypointTries; attempt++)
            {
                // A point in the disc of its wander, uniform over its area.
                double angle = 2 * Math.PI * MapNoise.Unit(courseSeed, k, (2 * attempt) + 1);
                double reach = drawn[2] * Math.Sqrt(MapNoise.Unit(courseSeed, k, 2 * attempt));
                (double X, double Z) moved = (drawn[0] + (reach * Math.Cos(angle)), drawn[1] + (reach * Math.Sin(angle)));
                if (k == course.Count - 1) moved = OnCoast(design, moved);
                if (Blocked(design, river, moved.X, moved.Z)) continue;
                at = moved;
                break;
            }

            if (k == course.Count - 1 && at == (drawn[0], drawn[1])) at = OnCoast(design, at);
            waypoints.Add(at);
        }

        double left = river.BasinHalfWidth * (1 + (river.BasinVary * Signed(MapNoise.Unit(seed ^ ShapeSalt, 0, 0))));
        double right = river.BasinHalfWidth * (1 + (river.BasinVary * Signed(MapNoise.Unit(seed ^ ShapeSalt, 0, 1))));
        double estuaryHalfWidth = river.EstuaryHalfWidth * (1 + (river.EstuaryVary * Signed(MapNoise.Unit(seed ^ ShapeSalt, 0, 2))));
        double estuaryLength = river.EstuaryLength * (1 + (river.EstuaryVary * Signed(MapNoise.Unit(seed ^ ShapeSalt, 0, 3))));

        List<(double X, double Z)> points = Wandered(design, river, Smooth(waypoints), seed);
        List<(double X, double Z)> channel = Meandered(river, points, estuaryLength, seed);
        // On out to sea across the coast band, straight off the drawn coast, so the estuary follows the river out to wherever the
        // coast resolves.
        (double X, double Z) mouth = points[^1];
        double ox = design.LandDistance(mouth.X - Step, mouth.Z) - design.LandDistance(mouth.X + Step, mouth.Z);
        double oz = design.LandDistance(mouth.X, mouth.Z - Step) - design.LandDistance(mouth.X, mouth.Z + Step);
        double outward = Math.Sqrt((ox * ox) + (oz * oz));
        if (outward > 0)
            for (double d = Step; d <= design.CoastBand; d += Step) points.Add((mouth.X + (ox / outward * d), mouth.Z + (oz / outward * d)));
        return new(river, choice, waypoints, points, left, right, estuaryHalfWidth, estuaryLength, channel);
    }

    /// <summary>
    /// The trunk's meandering channel (#11435): the course to its mouth at a finer step, each point moved across it by a sine of
    /// the design's amplitude and wavelength, its phase swayed by a seeded noise; whole from a little past where the meanders come
    /// in, easing back to the course before the estuary.
    /// </summary>
    private static List<(double X, double Z)> Meandered(DesignGreatRiver river, List<(double X, double Z)> course, double estuaryLength, ulong seed)
    {
        List<(double X, double Z)> fine = [course[0]];
        for (int k = 1; k < course.Count; k++)
            for (int s = 1; s <= ChannelSubsteps; s++)
            {
                double t = (double)s / ChannelSubsteps;
                fine.Add((course[k - 1].X + ((course[k].X - course[k - 1].X) * t), course[k - 1].Z + ((course[k].Z - course[k - 1].Z) * t)));
            }

        if (river.MeanderAmplitude <= 0) return fine;
        double[] at = new double[fine.Count];
        for (int k = 1; k < fine.Count; k++) at[k] = at[k - 1] + Math.Sqrt(Square(fine[k].X - fine[k - 1].X) + Square(fine[k].Z - fine[k - 1].Z));
        double total = at[^1], amplitude = river.MeanderAmplitude * river.FloorHalfWidth;
        ulong meanderSeed = seed ^ MeanderSalt;
        double phase = 2 * Math.PI * MapNoise.Unit(meanderSeed, 0, 0);
        List<(double X, double Z)> moved = new(fine.Count);
        for (int k = 0; k < fine.Count; k++)
        {
            (double X, double Z) a = fine[Math.Max(0, k - 1)], b = fine[Math.Min(fine.Count - 1, k + 1)];
            double dx = b.X - a.X, dz = b.Z - a.Z, length = Math.Sqrt((dx * dx) + (dz * dz));
            if (length <= 0 || total <= 0) { moved.Add(fine[k]); continue; }
            double share = at[k] / total;
            double inward = WorldMap.Smooth(Math.Clamp((share - river.MeanderFrom) / MeanderRamp, 0, 1));
            double seaward = WorldMap.Smooth(Math.Clamp(((total - at[k]) - estuaryLength) / (MeanderEstuaryEase * estuaryLength), 0, 1));
            double sway = MeanderSway * MapNoise.Gradient(meanderSeed, at[k] / (MeanderSwayWavelengths * river.MeanderWavelength), 0.5);
            double offset = amplitude * inward * seaward * Math.Sin((2 * Math.PI * at[k] / river.MeanderWavelength) + phase + sway);
            moved.Add((fine[k].X + (-dz / length * offset), fine[k].Z + (dx / length * offset)));
        }

        return moved;
    }

    /// <summary>A share in [0, 1) as one in [-1, 1).</summary>
    private static double Signed(double unit) => (2 * unit) - 1;

    /// <summary>The nearest point of the playable land's drawn outline: where a mouth meets the coast.</summary>
    private static (double X, double Z) OnCoast(ContinentDesign design, (double X, double Z) at)
    {
        (double X, double Z) best = at;
        double nearest = double.PositiveInfinity;
        foreach (DesignLand land in design.Land.Where(land => !land.Forbidden))
            for (int i = 0, j = land.Points.Count - 1; i < land.Points.Count; j = i++)
            {
                double[] a = land.Points[j], b = land.Points[i];
                double distance = DesignGeometry.SegmentDistance(at.X, at.Z, a, b, out double t);
                if (distance >= nearest) continue;
                nearest = distance;
                best = (a[0] + ((b[0] - a[0]) * t), a[1] + ((b[1] - a[1]) * t));
            }

        return best;
    }

    /// <summary>A Catmull-Rom curve through the waypoints, at about <see cref="Step"/>.</summary>
    private static List<(double X, double Z)> Smooth(List<(double X, double Z)> waypoints)
    {
        List<(double X, double Z)> points = [waypoints[0]];
        for (int k = 0; k + 1 < waypoints.Count; k++)
        {
            (double X, double Z) p0 = waypoints[Math.Max(0, k - 1)], p1 = waypoints[k], p2 = waypoints[k + 1], p3 = waypoints[Math.Min(waypoints.Count - 1, k + 2)];
            int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(Square(p2.X - p1.X) + Square(p2.Z - p1.Z)) / Step));
            for (int s = 1; s <= steps; s++)
            {
                double t = s / (double)steps, t2 = t * t, t3 = t2 * t;
                double x = 0.5 * ((2 * p1.X) + ((p2.X - p0.X) * t) + (((2 * p0.X) - (5 * p1.X) + (4 * p2.X) - p3.X) * t2) + (((3 * p1.X) - p0.X - (3 * p2.X) + p3.X) * t3));
                double z = 0.5 * ((2 * p1.Z) + ((p2.Z - p0.Z) * t) + (((2 * p0.Z) - (5 * p1.Z) + (4 * p2.Z) - p3.Z) * t2) + (((3 * p1.Z) - p0.Z - (3 * p2.Z) + p3.Z) * t3));
                points.Add((x, z));
            }
        }

        return points;
    }

    /// <summary>
    /// The course wandering sideways off its smooth curve by a seeded noise along it, fading out at head and mouth; where the
    /// wander would carry it onto ground it may not cross, that point keeps to the curve.
    /// </summary>
    private static List<(double X, double Z)> Wandered(ContinentDesign design, DesignGreatRiver river, List<(double X, double Z)> curve, ulong seed)
    {
        double total = 0;
        double[] at = new double[curve.Count];
        for (int k = 1; k < curve.Count; k++) at[k] = total += Math.Sqrt(Square(curve[k].X - curve[k - 1].X) + Square(curve[k].Z - curve[k - 1].Z));
        List<(double X, double Z)> points = new(curve.Count);
        for (int k = 0; k < curve.Count; k++)
        {
            (double X, double Z) a = curve[Math.Max(0, k - 1)], b = curve[Math.Min(curve.Count - 1, k + 1)];
            double dx = b.X - a.X, dz = b.Z - a.Z, length = Math.Sqrt((dx * dx) + (dz * dz));
            if (length <= 0 || total <= 0) { points.Add(curve[k]); continue; }
            double share = at[k] / total;
            double fade = WorldMap.Smooth(Math.Clamp(Math.Min(share, 1 - share) / WanderFade, 0, 1));
            double offset = river.Wander * fade * MapNoise.Fbm(seed ^ WanderSalt, at[k] / river.WanderWavelength, 0.5, 3, 0.5);
            (double X, double Z) moved = (curve[k].X + (-dz / length * offset), curve[k].Z + (dx / length * offset));
            points.Add(Blocked(design, river, moved.X, moved.Z) ? curve[k] : moved);
        }

        return points;
    }

    /// <summary>
    /// Where a point stands to the course: its distance (map units), which side (+1 left looking downstream, -1 right), and how
    /// far along the course its nearest point is, as a share from head (0) to mouth (1).
    /// </summary>
    internal (double Distance, int Side, double Share) Nearest(double u, double v)
    {
        double best = double.PositiveInfinity, share = 0;
        int side = 1;
        for (int k = 1; k < Points.Count; k++)
        {
            (double X, double Z) a = Points[k - 1], b = Points[k];
            double ex = b.X - a.X, ez = b.Z - a.Z, length = (ex * ex) + (ez * ez);
            double t = length <= 0 ? 0 : Math.Clamp((((u - a.X) * ex) + ((v - a.Z) * ez)) / length, 0, 1);
            double px = a.X + (ex * t) - u, pz = a.Z + (ez * t) - v, squared = (px * px) + (pz * pz);
            if (squared >= best) continue;
            best = squared;
            share = (along[k - 1] + ((along[k] - along[k - 1]) * t)) / Length;
            // Left of the downstream direction is where the cross product of the segment and the point is negative in x-z (z south).
            side = (ex * (v - a.Z)) - (ez * (u - a.X)) < 0 ? 1 : -1;
        }

        return (Math.Sqrt(best), side, share);
    }

    /// <summary>The basin's weight at a point (0 to 1): whole at the course, easing out across the side's half-width.</summary>
    internal double BasinWeight(double u, double v) => BasinWeight(Nearest(u, v));

    private double BasinWeight((double Distance, int Side, double Share) near)
    {
        double half = near.Side > 0 ? LeftHalfWidth : RightHalfWidth;
        return Math.Exp(-Square(near.Distance / half));
    }

    /// <summary>The valley floor's weight at a point (0 to 1): whole across most of its half-width, easing out at its edge.</summary>
    internal double FloorWeight(double u, double v) => FloorWeight(Nearest(u, v).Distance);

    private double FloorWeight(double distance)
    {
        double s = distance / River.FloorHalfWidth;
        return s <= FloorCore ? 1 : s >= 1 ? 0 : 1 - WorldMap.Smooth((s - FloorCore) / (1 - FloorCore));
    }

    /// <summary>
    /// The floor's and the basin's weights at a point and how far along the course from its seaward end its nearest point lies
    /// (map units).
    /// </summary>
    internal (double Floor, double Basin, double FromMouth) Laid(double u, double v)
    {
        (double Distance, int Side, double Share) near = Nearest(u, v);
        return (FloorWeight(near.Distance), BasinWeight(near), (1 - near.Share) * Length);
    }

    /// <summary>The share of the plain's uplift the river's basin and floor take at a point (-1 to 0).</summary>
    internal double Lift(double u, double v)
    {
        (double Distance, int Side, double Share) near = Nearest(u, v);
        return Math.Max(-1, (River.BasinLift * BasinWeight(near)) + (River.FloorLift * FloorWeight(near.Distance)));
    }

    /// <summary>The weight the river has at a point, for the influences page: its basin's, which its floor's sits inside.</summary>
    internal double Weight(double u, double v) => BasinWeight(u, v);

    /// <summary>
    /// Whether a point is the estuary's sea: near the mouth end of the course and within the funnel, which narrows from its
    /// half-width at the drawn coast to nothing its length inland (<paramref name="landDistance"/> is the design's signed
    /// distance to the outline, positive inland).
    /// </summary>
    internal bool InEstuary(double u, double v, double landDistance)
    {
        if (landDistance >= EstuaryLength) return false;
        (double distance, _, double share) = Nearest(u, v);
        if (share < 1 - EstuaryShare) return false;
        double width = EstuaryHalfWidth * Math.Min(EstuaryWidest, 1 - (landDistance / EstuaryLength));
        return distance < width;
    }

    private static double Square(double value) => value * value;
}

/// <summary>
/// The great river's trunk on the walked drainage (#11426): the river whose mouth drains the great river's basin, followed up
/// its largest inflow at every confluence to its head, with what the census and the settlements read of it.
/// </summary>
/// <param name="Stem">The trunk's reaches, mouth first.</param>
/// <param name="LengthMetres">The trunk's length from head to mouth.</param>
/// <param name="CatchmentSquareKilometres">The catchment at its mouth.</param>
/// <param name="InteriorSquareKilometres">The playable land the share is of: land neither forbidden nor past the frontier.</param>
/// <param name="FloodplainMetres">The floodplain's width across the trunk (the network's bankfull-and-storm ground), median and widest.</param>
/// <param name="WidestFloodplainNode">The trunk node where the floodplain is widest.</param>
/// <param name="LowGroundMetres">The low ground's width across the trunk (land within <see cref="LowGroundRise"/> of its water), median and widest.</param>
/// <param name="Tributaries">The tributaries joining the trunk: canoe rivers and boat rivers among them.</param>
/// <param name="CanyonNodes">Trunk nodes on the floodplain the design keeps clear of canyons that a canyon cuts at (none, by the rule).</param>
internal sealed record GreatRiverTrunk(
    GreatRiverCourse Course,
    Reach Mouth,
    IReadOnlyList<Reach> Stem,
    double LengthMetres,
    double CatchmentSquareKilometres,
    double InteriorSquareKilometres,
    (double Median, double Widest) FloodplainMetres,
    int WidestFloodplainNode,
    (double Median, double Widest) LowGroundMetres,
    (int Canoe, int Boat) Tributaries,
    IReadOnlyList<Confluence> Confluences,
    int CanyonNodes)
{
    /// <summary>A mouth drains the great river's basin where the basin weighs at least this at its last land node.</summary>
    private const double BasinMouth = 0.3;

    /// <summary>The trunk's width is read every this many nodes along it, out to this many cells either side.</summary>
    private const int WidthEvery = 16, WidthReachCells = 160;

    /// <summary>Land counts as the trunk's low ground within this height of its water (m).</summary>
    internal const double LowGroundRise = 10;

    private static readonly ConditionalWeakTable<WorldMap, GreatRiverTrunk?> Found = [];

    /// <summary>The share of the playable land the trunk drains.</summary>
    internal double CatchmentShare => InteriorSquareKilometres <= 0 ? 0 : CatchmentSquareKilometres / InteriorSquareKilometres;

    /// <summary>A continent's great river trunk; none for a world whose design asks for no great river.</summary>
    internal static GreatRiverTrunk? For(WorldMap map) =>
        map.RegionFrame is null && map.Scale.Continental && ContinentDesign.For(map.Configuration.Size) is ContinentDesign design
            && GreatRiverCourse.For(design, map.Configuration.Contract.GeographyNoiseSeed) is GreatRiverCourse course
            ? Found.GetValue(map, continent => Measure(continent, design, course))
            : null;

    /// <summary>The trunk's mouth: the largest river reaching the sea from the great river's basin; none if no river does.</summary>
    internal static Reach? MouthOf(WaterNetwork network, GreatRiverCourse course, double radius) => network.Mouths
        .Where(reach => course.BasinWeight(network.Grid.X(reach.Outlet) / radius, network.Grid.Z(reach.Outlet) / radius) >= BasinMouth)
        .OrderByDescending(reach => reach.CatchmentSquareKilometres).ThenBy(reach => reach.Id).FirstOrDefault();

    private static GreatRiverTrunk? Measure(WorldMap map, ContinentDesign design, GreatRiverCourse course)
    {
        MapDrainage drainage = MapRegions.For(map).Drainage;
        WaterNetwork network = drainage.Network;
        MapGrid grid = drainage.Grid;
        double radius = map.Radius;
        if (MouthOf(network, course, radius) is not Reach mouth) return null;

        Dictionary<int, Confluence> into = [];
        foreach (Confluence confluence in network.Confluences) into[confluence.Outflow] = confluence;
        List<Reach> stem = [mouth];
        List<Confluence> joins = [];
        (int canoe, int boat) = (0, 0);
        while (into.TryGetValue(stem[^1].Id, out Confluence? confluence) && confluence.Inflows.Length > 0)
        {
            Reach main = confluence.Inflows.Select(r => network.Reaches[r]).OrderByDescending(r => r.CatchmentSquareKilometres).ThenBy(r => r.Id).First();
            foreach (int r in confluence.Inflows)
            {
                if (r == main.Id) continue;
                if (network.Reaches[r].Flow >= WaterNetwork.CanoeFlow) canoe++;
                if (network.Reaches[r].Flow >= WaterNetwork.BoatFlow) boat++;
            }

            joins.Add(confluence);
            if (stem.Any(reach => reach.Id == main.Id)) break;
            stem.Add(main);
        }

        double interior = 0, cell = grid.Spacing * grid.Spacing / 1e6;
        for (int i = 0; i < grid.Count; i++)
        {
            if (drainage.ElevationAt(i) < GenerationConstants.WaterLevel) continue;
            double u = grid.X(i) / radius, v = grid.Z(i) / radius;
            if (design.LandAt(u, v) is { Forbidden: true } || design.BeyondFrontier(u, v)) continue;
            interior += cell;
        }

        // Widths across the trunk, every few nodes down it: stepping square off its course each way while the ground is
        // floodplain, or low. A canyon is counted where it cuts the floodplain the design keeps clear of them.
        List<double> floodplain = [], low = [];
        int canyonNodes = 0, widestNode = mouth.Outlet;
        double widest = 0;
        int[] nodes = [.. Enumerable.Reverse(stem).SelectMany((reach, r) => r == 0 ? reach.Nodes : reach.Nodes.Skip(1))];
        for (int k = 0; k < nodes.Length; k++)
        {
            int node = nodes[k];
            double x = grid.X(node), z = grid.Z(node);
            if (drainage.Canyons.At(x, z) is not null && course.FloorWeight(x / radius, z / radius) >= CanyonRule.FloodplainWeight) canyonNodes++;
            if (k % WidthEvery != 0 || k == 0 || k + 1 >= nodes.Length) continue;
            double dx = grid.X(nodes[k + 1]) - grid.X(nodes[k - 1]), dz = grid.Z(nodes[k + 1]) - grid.Z(nodes[k - 1]);
            double length = Math.Sqrt((dx * dx) + (dz * dz));
            if (length <= 0) continue;
            (double ax, double az) = (-dz / length, dx / length);
            double water = drainage.ElevationAt(node);
            floodplain.Add(Across(grid, node, ax, az, i => network.OnFloodplain(i)));
            if (floodplain[^1] > widest) (widest, widestNode) = (floodplain[^1], node);
            low.Add(Across(grid, node, ax, az, i => drainage.ElevationAt(i) <= water + LowGroundRise));
        }

        return new(course, mouth, stem, stem.Sum(reach => reach.LengthMetres), mouth.CatchmentSquareKilometres, interior,
            Spread(floodplain), widestNode, Spread(low), (canoe, boat), joins, canyonNodes);
    }

    /// <summary>How wide (m) the run of ground a test holds is across a node, square to the course (<paramref name="ax"/>, <paramref name="az"/>).</summary>
    private static double Across(MapGrid grid, int node, double ax, double az, Func<int, bool> holds)
    {
        double x = grid.X(node), z = grid.Z(node);
        int Run(double sign)
        {
            int cells = 0;
            for (int s = 1; s <= WidthReachCells; s++)
            {
                double px = x + (sign * ax * s * grid.Spacing), pz = z + (sign * az * s * grid.Spacing);
                if (Math.Abs(px) >= grid.Radius || Math.Abs(pz) >= grid.Radius || !holds(grid.Nearest(px, pz))) break;
                cells = s;
            }

            return cells;
        }

        return (Run(1) + Run(-1) + 1) * grid.Spacing;
    }

    private static (double Median, double Widest) Spread(List<double> widths)
    {
        if (widths.Count == 0) return (0, 0);
        widths.Sort();
        return (widths[widths.Count / 2], widths[^1]);
    }
}
