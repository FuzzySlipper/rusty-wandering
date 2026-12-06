using System.Numerics;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>What a box of the diggers' water works is made of.</summary>
internal enum WorksMaterial : byte
{
    /// <summary>The dam's big dressed blocks.</summary>
    Masonry,
    /// <summary>The flume's trestle posts and ties.</summary>
    Timber,
    /// <summary>The silt filling the dry reservoir behind the dam.</summary>
    Silt,
}

/// <summary>
/// One box of the works in world metres: its middle, half extents, and its turn about +Y (radians, +x toward -z, as
/// <see cref="System.Numerics.Matrix4x4.CreateRotationY(float)"/> turns), and whether a body collides with it.
/// </summary>
internal readonly record struct WorksBox(Vector3 Centre, Vector3 Half, float Yaw, WorksMaterial Material, bool Collides = true);

/// <summary>How a span of the flume stands.</summary>
internal enum FlumeState : byte
{
    Standing,
    /// <summary>Sagging where the span past it has fallen: its far end dropped.</summary>
    Sagging,
    /// <summary>The broken last span over the portal, hanging down from its upper end.</summary>
    Hanging,
    /// <summary>Fallen to the ground below its place, on its side.</summary>
    Fallen,
}

/// <summary>
/// One span of the flume: its trough's floor from one end to the other, in world metres, how it stands, and its roll about its
/// own length (a fallen span lies on its side); a fallen span also keeps where it stood, its trestles' stumps left there.
/// </summary>
internal readonly record struct FlumeSpan(Vector3 From, Vector3 To, FlumeState State, float Roll = 0f, Vector3 StoodFrom = default, Vector3 StoodTo = default);

/// <summary>
/// The diggers' water works above an excavation (#11398; Patch, 2026-12-04, board den-01M90AWSV93MZK0F1T05RTK1T0: hydraulic
/// miners): a dry dam of dressed blocks across a walked stream on the plateau behind the canyon's rim, its sluice gate over the
/// stream and the reservoir behind it silted up and dry, and a carved flume on timber trestles from the dam to the rim above the
/// portal and down the canyon's wall in switchbacks, broken and sagging in places, its last span hanging over the portal.
/// </summary>
/// <param name="Reach">The walked reach the dam stands across.</param>
/// <param name="Gate">Where the sluice gate stands: the middle of its sill over the stream's bed.</param>
/// <param name="GateYaw">The gate's turn: its front (-z) faces downstream.</param>
/// <param name="GateScale">The gate's size against its piece's (a crest this many times its 3.5 m).</param>
/// <param name="Crest">The dam's crest, world metres.</param>
/// <param name="DamLength">The dam's length across the valley, metres.</param>
/// <param name="FlumeMetres">The flume's length from the dam to the portal, metres.</param>
internal sealed record DiggerWaterWorks(int Reach, Vector3 Gate, float GateYaw, float GateScale, float Crest, float DamLength, float FlumeMetres,
    IReadOnlyList<WorksBox> Boxes, IReadOnlyList<FlumeSpan> Flume)
{
    /// <summary>The works' bounds in world metres, for drawing and collision.</summary>
    internal (Vector3 Min, Vector3 Max) Bounds
    {
        get
        {
            Vector3 min = Gate, max = Gate;
            foreach (FlumeSpan span in Flume)
            {
                min = Vector3.Min(min, Vector3.Min(span.From, span.To));
                max = Vector3.Max(max, Vector3.Max(span.From, span.To));
            }

            foreach (WorksBox box in Boxes)
            {
                float r = box.Half.Length();
                min = Vector3.Min(min, box.Centre - new Vector3(r));
                max = Vector3.Max(max, box.Centre + new Vector3(r));
            }

            return (min, max);
        }
    }
}

/// <summary>
/// Plans the diggers' water works for an excavation (#11398). Pure and Engine-free: it reads the walked ground, the excavation's
/// frame and the walked drainage's reaches, and is deterministic per site. An excavation with no walked stream on its own side of
/// the canyon within reach of the rim above its portal, or none whose valley a dam closes, gets no works.
/// </summary>
internal static class DiggerWaterWorksPlanner
{
    /// <summary>A stream is looked for this far from the rim above the portal.</summary>
    internal const double StreamReachMetres = 900;

    /// <summary>The rim is looked for this far into the land from the wall's foot.</summary>
    private const double RimSearchMetres = 320;

    /// <summary>The rim: where the ground behind the wall rises less than this over the next stretch.</summary>
    private const double RimFlatSlope = 0.3, RimFlatRun = 16;

    /// <summary>The dam's crest stands this high over the stream's bed at most and at least; its length across at most.</summary>
    private const int MostCrest = 9, LeastCrest = 4;
    private const double MostDamLength = 90;

    /// <summary>The sluice gate's piece is this tall and this wide (authoring/tools/diggers/props.py's sluice_gate).</summary>
    internal const float GateHeight = 3.5f, GateHalfWidth = 2.5f;

    /// <summary>The dam's blocks: a course's height, a block's length, the dam's thickness, the joint between blocks.</summary>
    private const float Course = 0.875f, BlockLength = 1.75f, DamThickness = 2.6f, Joint = 0.03f;

    /// <summary>The reservoir's silt lies this far under the crest, over this far upstream, in cells this wide.</summary>
    private const float SiltUnderCrest = 1.6f, SiltUpstream = 44f, SiltCell = 2f;

    /// <summary>The flume's spans are about this long (the piece's 6 m trough), its trough this high over its trestle's foot.</summary>
    internal const float SpanMetres = 6f, TroughOverFoot = 3f;

    /// <summary>The piece's trestles stand this far along its span from its middle, their legs this far either side.</summary>
    internal const float TrestleAlong = 2.4f, TrestleAside = 1.05f;

    /// <summary>The flume runs at least this far over the ground on the plateau, falling at least this much a metre.</summary>
    private const double PlateauClear = 1.0, PlateauFall = 0.003;

    /// <summary>No trestle under the flume on its way to the rim stands taller than this.</summary>
    private const double MostTrestle = 18;

    /// <summary>
    /// Down the wall: switchbacks this far either side of the portal's line, falling at most this much a metre, the trough at
    /// least this far over the ground and this far off it toward the canyon, ending this far aside of the portal and this far
    /// over its floor.
    /// </summary>
    private const double LegHalf = 18, MostLegFall = 0.22, WallClear = 2.5, WallStandOff = 1.5, EndAside = 9, EndOverFloor = 9.5;

    /// <summary>The way in's floor stays clear of posts this far either side of its line, out to this far before the wall.</summary>
    private const double WayClearAside = 5, WayClearOut = -26;

    /// <summary>A trestle's post and the ties between a pair of them.</summary>
    private const float PostHalf = 0.13f, TieEvery = 4f, TieHalf = 0.09f;

    private const ulong WorksSalt = 0xD1A3_F70EUL;

    /// <summary>The works for an excavation, or null where it has none; why, when it has none.</summary>
    internal static DiggerWaterWorks? Plan(CanyonStructure structure, Func<double, double, double> ground, MapDrainage? drainage, out string why)
    {
        CanyonStructureSite site = structure.Site;
        if (drainage is null)
        {
            why = "no walked drainage";
            return null;
        }

        ulong seed = CavePlacement.Mix(site.Seed ^ WorksSalt);
        int side = (seed & 1) == 0 ? 1 : -1;
        double GroundAt(double t, double a)
        {
            Vector3 w = site.ToWorld(t, 0, a);
            return ground(w.X, w.Z);
        }

        double? RimIn(double a)
        {
            for (double t = 0; t < RimSearchMetres; t += 2)
            {
                double here = GroundAt(t, a);
                if (here - site.FootY < site.Rise) continue;
                if (GroundAt(t + RimFlatRun, a) - here < RimFlatSlope * RimFlatRun) return t;
            }

            return null;
        }

        double startAcross = side * LegHalf;
        if (RimIn(startAcross) is not double rimT)
        {
            why = "no rim above the portal";
            return null;
        }

        Vector3 rim = site.ToWorld(rimT + 3, 0, startAcross);
        double rimY = GroundAt(rimT + 3, startAcross);
        rim.Y = (float)(rimY + PlateauClear + 0.5);

        // Where a dam could stand: across the walked streams on this side of the canyon behind the rim, and across the dry gullies
        // in the ground there; the shortest dams nearest the rim first, a stream's before a gully's.
        Counts counts = new();
        List<DamSite> sites = [];
        HashSet<int> reaches = [.. drainage.RiverNodesWithin(rim.X, rim.Z, StreamReachMetres).Where(n => FrameIn(site, n.X, n.Z) > rimT).Select(n => n.Reach)];
        foreach (int reach in reaches)
        {
            RiverPoint[] channel = drainage.ShapedReach(reach);
            for (int i = 1; i + 1 < channel.Length; i += 2)
            {
                RiverPoint p = channel[i];
                Vector2 down = Vector2.Normalize(new Vector2((float)(channel[i + 1].X - channel[i - 1].X), (float)(channel[i + 1].Z - channel[i - 1].Z)));
                if (!float.IsFinite(down.X)) continue;
                if (Dam(site, p.X, p.Z, down, rim, rimT, ground, counts) is DamSite dam) sites.Add(dam with { Reach = reach, Channel = channel });
            }
        }

        foreach (DamSite gully in Gullies(site, rim, rimT, ground, counts)) sites.Add(gully);
        if (sites.Count == 0)
        {
            why = counts.Why(reaches.Count);
            return null;
        }

        foreach (DamSite dam in sites.OrderBy(d => d.Reach < 0).ThenBy(d => d.Score))
        {
            (Vector3 gate, Vector2 down, int crest, double left, double right) = (dam.Gate, dam.Down, dam.Crest, dam.Left, dam.Right);
            List<FlumeSpan> flume = [];
            List<WorksBox> boxes = [];
            Vector2 across = new(-down.Y, down.X);
            float halfGate = GateHalfWidth * crest / GateHeight;
            // The flume takes the water off beside the gate on the side toward the rim.
            float off = Vector2.Dot(new Vector2(rim.X - gate.X, rim.Z - gate.Z), across) >= 0 ? 1 : -1;
            Vector2 take = new Vector2(gate.X, gate.Z) + (across * off * (halfGate + 2.5f)) + (down * ((DamThickness / 2) + 1.5f));
            Vector3 intake = new(take.X, gate.Y + crest - 1.2f, take.Y);
            if (!Plateau(intake, rim, ground, flume))
            {
                counts.Plateau++;
                continue;
            }

            int wallFrom = flume.Count;
            if (!Wall(site, flume[^1].To, rimT, side, GroundAt, flume))
            {
                counts.Wall++;
                continue;
            }

            Break(flume, wallFrom, seed, ground);
            DamBlocks(gate, down, crest, left, right, halfGate, seed, ground, boxes);
            Silt(gate, down, crest, left, right, dam.Channel, ground, boxes);
            Posts(site, structure, flume, ground, seed, boxes);
            float length = 0;
            foreach (FlumeSpan span in flume)
            {
                if (span.State != FlumeState.Fallen) length += Vector3.Distance(span.From, span.To);
            }

            why = "";
            return new DiggerWaterWorks(dam.Reach, gate, MathF.Atan2(-down.X, -down.Y), crest / GateHeight, gate.Y + crest,
                (float)(left + right), length, boxes, flume);
        }

        why = counts.Why(reaches.Count);
        return null;
    }

    /// <summary>
    /// A place a dam could stand: its gate (its sill on the bed), the way downstream, its crest over the bed, its length either
    /// side of the gate, and the walked reach it stands across with that reach's channel (none, -1, for a dry gully).
    /// </summary>
    private sealed record DamSite(Vector3 Gate, Vector2 Down, int Crest, double Left, double Right, double Score, int Reach = -1, RiverPoint[]? ChannelOrNull = null)
    {
        internal RiverPoint[] Channel { get => ChannelOrNull ?? []; init => ChannelOrNull = value; }
    }

    /// <summary>Why the places looked at would not take a dam or its flume.</summary>
    private sealed class Counts
    {
        internal int Looked, Bank, Low, Plateau, Wall;

        internal string Why(int streams) => FormattableString.Invariant(
            $"no dam: {streams} streams and the gullies behind the rim, {Looked} places looked at; {Bank} valleys too wide, {Low} too low to feed the rim, {Plateau} flumes blocked on the way, {Wall} no way down the wall");
    }

    /// <summary>How far a world point lies into the land along the excavation's frame.</summary>
    private static double FrameIn(CanyonStructureSite site, double x, double z) => ((x - site.OriginX) * site.InX) + ((z - site.OriginZ) * site.InZ);

    /// <summary>
    /// A dam across a valley at a point, the way downstream given: as tall a crest as closes the valley within the dam's length,
    /// its outlet high enough to run the flume to the rim; null where none does. Scored by its length and its distance to the rim.
    /// </summary>
    private static DamSite? Dam(CanyonStructureSite site, double x, double z, Vector2 down, Vector3 rim, double rimT, Func<double, double, double> ground, Counts counts)
    {
        const double Step = 3;
        double distance = Math.Sqrt(((x - rim.X) * (x - rim.X)) + ((z - rim.Z) * (z - rim.Z)));
        if (distance > StreamReachMetres || FrameIn(site, x, z) < rimT + 12) return null;
        counts.Looked++;
        Vector2 across = new(-down.Y, down.X);
        double bed = ground(x, z);
        bool high = false;
        for (int crest = MostCrest; crest >= LeastCrest; crest--)
        {
            double top = bed + crest;
            if (top - 1.2 < rim.Y + (distance * PlateauFall)) break;
            high = true;
            double Closes(int sign)
            {
                for (double u = Step; u <= MostDamLength; u += Step)
                {
                    if (ground(x + (across.X * sign * u), z + (across.Y * sign * u)) >= top) return u;
                }

                return double.PositiveInfinity;
            }

            double left = Closes(-1), right = Closes(1);
            if (left + right > MostDamLength) continue;
            return new DamSite(new Vector3((float)x, (float)bed, (float)z), down, crest, left, right, left + right + (distance * 0.1));
        }

        if (high) counts.Bank++;
        else counts.Low++;
        return null;
    }

    /// <summary>The dry gullies are looked for on this grid behind the rim, this far in and either side of the portal.</summary>
    private const double GullyStep = 24, GullyIn = 600, GullyAside = 500;

    /// <summary>
    /// Dams across the dry gullies behind the rim: points of a grid there whose ground a crest closes across one of four ways,
    /// the gully running downhill the other way.
    /// </summary>
    private static IEnumerable<DamSite> Gullies(CanyonStructureSite site, Vector3 rim, double rimT, Func<double, double, double> ground, Counts counts)
    {
        Vector2[] ways = [new(1, 0), Vector2.Normalize(new Vector2(1, 1)), new(0, 1), Vector2.Normalize(new Vector2(-1, 1))];
        for (double t = rimT + 24; t <= rimT + GullyIn; t += GullyStep)
        for (double a = -GullyAside; a <= GullyAside; a += GullyStep)
        {
            Vector3 w = site.ToWorld(t, 0, a);
            double here = ground(w.X, w.Z);
            DamSite? best = null;
            foreach (Vector2 way in ways)
            {
                // A gully's bed: lower than the ground either side of it across the way, the gully running along it.
                Vector2 across = new(-way.Y, way.X);
                if (ground(w.X + (across.X * 12), w.Z + (across.Y * 12)) < here + 2 || ground(w.X - (across.X * 12), w.Z - (across.Y * 12)) < here + 2) continue;
                double ahead = ground(w.X + (way.X * 16), w.Z + (way.Y * 16)), behind = ground(w.X - (way.X * 16), w.Z - (way.Y * 16));
                Vector2 down = ahead <= behind ? way : -way;
                if (Dam(site, w.X, w.Z, down, rim, rimT, ground, counts) is DamSite dam && (best is null || dam.Score < best.Score)) best = dam;
            }

            if (best is not null) yield return best;
        }
    }

    /// <summary>
    /// The flume from the dam's intake to the rim above the portal, falling evenly at least so much and running a metre over the
    /// ground at least; false where a trestle on the way would stand too tall (a valley or the canyon between).
    /// </summary>
    private static bool Plateau(Vector3 intake, Vector3 rim, Func<double, double, double> ground, List<FlumeSpan> flume)
    {
        Vector2 run = new(rim.X - intake.X, rim.Z - intake.Z);
        double length = run.Length();
        int spans = Math.Max(1, (int)Math.Round(length / SpanMetres));
        double fall = Math.Max(intake.Y - rim.Y, length * PlateauFall);
        Vector3 Point(int k)
        {
            double s = k / (double)spans;
            double x = intake.X + (run.X * s), z = intake.Z + (run.Y * s);
            return new Vector3((float)x, (float)(intake.Y - (fall * s)), (float)z);
        }

        for (int k = 0; k < spans; k++)
        {
            Vector3 from = Point(k), to = Point(k + 1);
            Vector3 mid = (from + to) / 2;
            if (mid.Y - ground(mid.X, mid.Z) > MostTrestle + TroughOverFoot) return false;
            flume.Add(new FlumeSpan(from, to, FlumeState.Standing));
        }

        return true;
    }

    /// <summary>
    /// The flume down the canyon's wall from the rim: switchbacks across the portal's line, each falling evenly, every point as far
    /// in toward the wall as keeps the trough clear of it, ending aside of the portal, out before its face, over its lintel.
    /// </summary>
    private static bool Wall(CanyonStructureSite site, Vector3 start, double rimT, int side, Func<double, double, double> groundAt, List<FlumeSpan> flume)
    {
        double top = start.Y, end = site.FootY + EndOverFloor;
        double drop = top - end;
        if (drop <= 0) return false;
        // Legs from one side of the portal's line to the other; the last from the far side to the portal's.
        double fullLeg = 2 * LegHalf;
        int legs = 1;
        while (drop / (((legs - 1) * fullLeg) + LegHalf + EndAside) > MostLegFall) legs++;
        double endAcross = side * (legs % 2 == 1 ? -1 : 1) * EndAside;
        List<(double A, double Along)> corners = [(side * LegHalf, 0)];
        double along = 0, a = side * LegHalf;
        for (int leg = 0; leg < legs; leg++)
        {
            double to = leg == legs - 1 ? endAcross : -a;
            along += Math.Abs(to - a);
            corners.Add((to, along));
            a = to;
        }

        double In(double y, double across)
        {
            double t = WayClearOut;
            while (t < rimT && groundAt(t + 1, across) <= y - WallClear) t += 1;
            return Math.Min(t - WallStandOff, rimT);
        }

        Vector3 Point(double across, double y) => site.ToWorld(In(y, across), y, across);

        Vector3 previous = start;
        for (int c = 0; c + 1 < corners.Count; c++)
        {
            (double a0, double s0) = corners[c];
            (double a1, double s1) = corners[c + 1];
            int spans = Math.Max(1, (int)Math.Round(Math.Abs(a1 - a0) / SpanMetres));
            for (int k = 1; k <= spans; k++)
            {
                double f = k / (double)spans;
                double across = a0 + ((a1 - a0) * f), s = s0 + ((s1 - s0) * f);
                double y = top - (drop * s / along);
                Vector3 next = Point(across, y);
                flume.Add(new FlumeSpan(previous, next, FlumeState.Standing));
                previous = next;
            }
        }

        return true;
    }

    /// <summary>
    /// Breaks the flume: on the wall a span or two gone (fallen to the ground below, the span above them sagging), on a long
    /// plateau run one span sagging, and past its end beside the portal a broken span hanging down from it, on away from the portal.
    /// </summary>
    private static void Break(List<FlumeSpan> flume, int wallFrom, ulong seed, Func<double, double, double> ground)
    {
        int wallSpans = flume.Count - wallFrom;
        FlumeSpan end = flume[^1];
        Vector3 dir = end.To - end.From;
        Vector2 flat = Vector2.Normalize(new Vector2(dir.X, dir.Z));
        const float HangPitch = 0.65f;
        flume.Add(new FlumeSpan(end.To, end.To + new Vector3(flat.X * SpanMetres * MathF.Cos(HangPitch), -SpanMetres * MathF.Sin(HangPitch),
            flat.Y * SpanMetres * MathF.Cos(HangPitch)), FlumeState.Hanging));

        int gaps = wallSpans >= 10 ? 2 : wallSpans >= 5 ? 1 : 0;
        for (int g = 0; g < gaps; g++)
        {
            int range = wallSpans - 4;
            int i = wallFrom + 2 + (int)(CavePlacement.Mix(seed ^ (ulong)(g + 1)) % (ulong)range);
            if (flume[i].State != FlumeState.Standing || flume[i - 1].State != FlumeState.Standing) continue;
            FlumeSpan gone = flume[i];
            Vector3 mid = (gone.From + gone.To) / 2;
            Vector3 half = (gone.To - gone.From) / 2;
            half.Y = 0;
            // Fallen: its trough a little over the ground below, turned off its line and rolled onto its side.
            float turn = 0.5f * ((CavePlacement.Mix(seed ^ 0x51UL ^ (ulong)g) % 2 == 0) ? 1 : -1);
            Vector3 turned = new((half.X * MathF.Cos(turn)) - (half.Z * MathF.Sin(turn)), 0, (half.X * MathF.Sin(turn)) + (half.Z * MathF.Cos(turn)));
            Vector3 from = new(mid.X - turned.X, (float)ground(mid.X - turned.X, mid.Z - turned.Z) + 0.6f, mid.Z - turned.Z);
            Vector3 to = new(mid.X + turned.X, (float)ground(mid.X + turned.X, mid.Z + turned.Z) + 0.6f, mid.Z + turned.Z);
            flume[i] = new FlumeSpan(from, to, FlumeState.Fallen, 1.7f, gone.From, gone.To);
            FlumeSpan above = flume[i - 1];
            flume[i - 1] = above with { To = above.To - new Vector3(0, 1.3f, 0), State = FlumeState.Sagging };
        }

        int plateau = wallFrom;
        if (plateau >= 8)
        {
            int i = 2 + (int)(CavePlacement.Mix(seed ^ 0x77UL) % (ulong)(plateau - 4));
            FlumeSpan sag = flume[i];
            flume[i] = sag with { To = sag.To - new Vector3(0, 0.7f, 0), State = FlumeState.Sagging };
        }
    }

    /// <summary>
    /// The dam's dressed blocks: courses across the valley from bank to bank either side of the gate, each block sunk into the
    /// ground under it, the courses' joints staggered, a few of the top course's blocks gone.
    /// </summary>
    private static void DamBlocks(Vector3 gate, Vector2 down, int crest, double left, double right, float halfGate, ulong seed,
        Func<double, double, double> ground, List<WorksBox> boxes)
    {
        Vector2 across = new(-down.Y, down.X);
        float yaw = MathF.Atan2(-across.Y, across.X);
        int courses = (int)MathF.Round(crest / Course);
        foreach (int sign in (ReadOnlySpan<int>)[-1, 1])
        {
            double reach = (sign < 0 ? left : right) + 1;
            for (int c = 0; c < courses; c++)
            {
                float y0 = gate.Y + (c * Course);
                float stagger = c % 2 == 0 ? 0 : BlockLength / 2;
                for (float u = halfGate - stagger; u < reach; u += BlockLength)
                {
                    float from = Math.Max(u, halfGate), to = Math.Min(u + BlockLength, (float)reach);
                    if (to - from < 0.4f) continue;
                    float mu = sign * (from + to) / 2;
                    Vector2 at = new Vector2(gate.X, gate.Z) + (across * mu);
                    if (ground(at.X, at.Y) > y0 + Course) continue;
                    if (c == courses - 1 && CavePlacement.Mix(seed ^ (ulong)(uint)(int)(mu * 8)) % 7 == 0) continue;
                    // The lowest course reaches down into the ground under it.
                    float bottom = c == 0 ? Math.Min(y0, (float)ground(at.X, at.Y) - 1) : y0;
                    float topY = y0 + Course;
                    boxes.Add(new WorksBox(new Vector3(at.X, (bottom + topY) / 2, at.Y),
                        new Vector3(((to - from) / 2) - Joint, ((topY - bottom) / 2) - Joint, DamThickness / 2), yaw, WorksMaterial.Masonry));
                }
            }
        }
    }

    /// <summary>
    /// The dry reservoir behind the dam: silt laid level a little under the crest over the ground lower than it upstream, cut
    /// through where the stream runs.
    /// </summary>
    private static void Silt(Vector3 gate, Vector2 down, int crest, double left, double right, RiverPoint[] channel, Func<double, double, double> ground,
        List<WorksBox> boxes)
    {
        Vector2 across = new(-down.Y, down.X);
        float yaw = MathF.Atan2(-across.Y, across.X);
        float level = gate.Y + crest - SiltUnderCrest;
        double width = Math.Max(left, right) + 8;
        for (float v = (DamThickness / 2) + (SiltCell / 2); v < SiltUpstream; v += SiltCell)
        for (float u = (float)-width; u <= width; u += SiltCell)
        {
            Vector2 at = new Vector2(gate.X, gate.Z) - (down * v) + (across * u);
            double here = ground(at.X, at.Y);
            if (here > level - 0.2) continue;
            bool stream = false;
            foreach (RiverPoint p in channel)
            {
                double dx = p.X - at.X, dz = p.Z - at.Y, r = p.HalfWidth + 1.5;
                if ((dx * dx) + (dz * dz) < r * r)
                {
                    stream = true;
                    break;
                }
            }

            if (stream) continue;
            float bottom = (float)here - 1;
            boxes.Add(new WorksBox(new Vector3(at.X, (bottom + level) / 2, at.Y), new Vector3(SiltCell / 2, (level - bottom) / 2, SiltCell / 2), yaw,
                WorksMaterial.Silt));
        }
    }

    /// <summary>
    /// The trestles' posts under each standing or sagging span where its piece's own legs do not reach the ground: a post under each
    /// leg down into the ground, tied across every few metres; a fallen span's posts left standing as broken stumps. None on the
    /// way in's floor before the portal.
    /// </summary>
    private static void Posts(CanyonStructureSite site, CanyonStructure structure, List<FlumeSpan> flume, Func<double, double, double> ground, ulong seed,
        List<WorksBox> boxes)
    {
        double way = structure.WayAcross;
        for (int i = 0; i < flume.Count; i++)
        {
            FlumeSpan span = flume[i];
            if (span.State == FlumeState.Hanging) continue;
            FlumeSpan placed = span;
            float share = 1f;
            if (span.State == FlumeState.Fallen)
            {
                // Its posts stand where it stood, broken off part way.
                placed = new FlumeSpan(span.StoodFrom, span.StoodTo, FlumeState.Standing);
                share = 0.35f + (CavePlacement.Mix(seed ^ (ulong)i) % 40 / 100f);
            }

            Vector3 dir = placed.To - placed.From;
            Vector2 flat = new(dir.X, dir.Z);
            if (flat.LengthSquared() < 1e-4f) continue;
            flat = Vector2.Normalize(flat);
            Vector2 side = new(-flat.Y, flat.X);
            float yaw = MathF.Atan2(-flat.Y, flat.X);
            Vector3 mid = (placed.From + placed.To) / 2;
            float slope = dir.Y / new Vector2(dir.X, dir.Z).Length();
            foreach (float along in (ReadOnlySpan<float>)[-TrestleAlong, TrestleAlong])
            {
                float footY = mid.Y + (slope * along) - TroughOverFoot;
                Vector2 at = new Vector2(mid.X, mid.Z) + (flat * along);
                float lowest = float.MaxValue;
                foreach (float aside in (ReadOnlySpan<float>)[-TrestleAside, TrestleAside])
                {
                    Vector2 leg = at + (side * aside);
                    double t = FrameIn(site, leg.X, leg.Y), a = ((leg.X - site.OriginX) * site.Across.X) + ((leg.Y - site.OriginZ) * site.Across.Z);
                    if (t > WayClearOut && t < 2 && Math.Abs(a - way) < WayClearAside) continue;
                    float floor = (float)ground(leg.X, leg.Y);
                    lowest = Math.Min(lowest, floor);
                    if (footY - floor < 0.2f) continue;
                    float bottom = floor - 1;
                    float top = bottom + ((footY - bottom) * share);
                    boxes.Add(new WorksBox(new Vector3(leg.X, (bottom + top) / 2, leg.Y), new Vector3(PostHalf, (top - bottom) / 2, PostHalf), yaw,
                        WorksMaterial.Timber));
                }

                if (share < 1f || lowest == float.MaxValue) continue;
                for (float y = footY - TieEvery; y > lowest + 1; y -= TieEvery)
                {
                    boxes.Add(new WorksBox(new Vector3(at.X, y, at.Y), new Vector3(TieHalf, TieHalf, TrestleAside + PostHalf), yaw, WorksMaterial.Timber, false));
                }
            }
        }
    }
}
