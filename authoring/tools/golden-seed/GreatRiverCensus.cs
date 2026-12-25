using System.Globalization;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Land;

namespace GoldenSeed;

/// <summary>
/// The great river's census (#11426): which course the seed drew, and the trunk on the walked drainage: its length, the share
/// of the playable land it drains, its mean discharge at the mouth, its floodplain's width, the tributaries joining it (the
/// large confluences, future town and village sites), and that no canyon cuts its floodplain.
/// </summary>
internal static class GreatRiverCensus
{
    /// <param name="picture">A PPM to draw the walked rivers, the drawn course and the trunk to; null draws none.</param>
    internal static int Run(WorldMap map, Action<string> log, string? picture = null)
    {
        ulong seed = map.Configuration.Seed;
        if (GreatRiverTrunk.For(map) is not GreatRiverTrunk trunk)
        {
            log($"great river: seed {seed}: no trunk (the design asks for none, or no mouth drains its basin)");
            return 1;
        }

        GreatRiverCourse course = trunk.Course;
        MapGrid grid = MapRegions.For(map).Drainage.Grid;
        string Km(double metres) => (metres / 1000).ToString("F0", CultureInfo.InvariantCulture);
        string At(int node) => FormattableString.Invariant($"({grid.X(node) / 1000:F0}, {grid.Z(node) / 1000:F0}) km");
        log(FormattableString.Invariant($"great river: seed {seed}: course {course.Choice + 1} of {course.River.Courses.Count}, {course.Length * map.Radius / 1000:F0} km drawn; waypoints {string.Join(" → ", course.Waypoints.Select(p => $"({p.X:F2}, {p.Z:F2})"))}; basin half-widths {course.LeftHalfWidth:F3} left, {course.RightHalfWidth:F3} right; estuary {course.EstuaryHalfWidth * map.Radius / 1000:F1} km wide each side, {course.EstuaryLength * map.Radius / 1000:F0} km inland"));
        log(FormattableString.Invariant($"  trunk length {Km(trunk.LengthMetres)} km over {trunk.Stem.Count} reaches, from {At(trunk.Stem[^1].Source)} to its mouth at {At(trunk.Mouth.Outlet)} (sea at {At(trunk.Mouth.SeaNode >= 0 ? trunk.Mouth.SeaNode : trunk.Mouth.Outlet)})"));
        log(FormattableString.Invariant($"  catchment {trunk.CatchmentSquareKilometres:F0} km² of {trunk.InteriorSquareKilometres:F0} km² playable land: {100 * trunk.CatchmentShare:F1}%"));
        log(FormattableString.Invariant($"  mean discharge at the mouth {trunk.Mouth.Flow:F0} m³/s ({trunk.Mouth.Class}, {trunk.Mouth.Channel}, {trunk.Mouth.Width:F0} m wide)"));
        log(FormattableString.Invariant($"  floodplain width median {trunk.FloodplainMetres.Median / 1000:F2} km, widest {trunk.FloodplainMetres.Widest / 1000:F2} km at {At(trunk.WidestFloodplainNode)}; low ground (within {GreatRiverTrunk.LowGroundRise:F0} m of the water) median {trunk.LowGroundMetres.Median / 1000:F2} km, widest {trunk.LowGroundMetres.Widest / 1000:F2} km"));
        log(FormattableString.Invariant($"  tributaries joining: {trunk.Confluences.Count} confluences, {trunk.Tributaries.Canoe} canoe rivers ({trunk.Tributaries.Boat} boat rivers) among them"));
        log(FormattableString.Invariant($"  canyon on the trunk: {trunk.CanyonNodes} nodes"));
        // The meander belt (#11435): how far the trunk swings off the drawn course on its lower course, above the estuary, and how
        // much longer it runs there than the course.
        double estuaryShare = course.EstuaryLength * 2 / course.Length;
        List<(double Share, double Off, int Node)> lower = [];
        int inChannel = 0;
        foreach (int node in trunk.Stem.SelectMany(reach => reach.Nodes).Distinct())
        {
            (double distance, int _, double share) = course.Nearest(grid.X(node) / map.Radius, grid.Z(node) / map.Radius);
            if (share < course.River.MeanderFrom + 0.1 || share > 1 - estuaryShare) continue;
            lower.Add((share, distance * map.Radius, node));
            if (course.ChannelDistance(grid.X(node) / map.Radius, grid.Z(node) / map.Radius) * map.Radius <= course.River.ChannelHalfWidthMetres + grid.Spacing) inChannel++;
        }

        if (lower.Count > 1)
        {
            double[] off = [.. lower.Select(n => n.Off).Order()];
            (double Share, double Off, int Node)[] along = [.. lower.OrderBy(n => n.Share)];
            double run = 0;
            for (int k = 1; k < along.Length; k++) run += Math.Min(2 * grid.Spacing, Math.Sqrt(Math.Pow(grid.X(along[k].Node) - grid.X(along[k - 1].Node), 2) + Math.Pow(grid.Z(along[k].Node) - grid.Z(along[k - 1].Node), 2)));
            double drawn = (along[^1].Share - along[0].Share) * course.Length * map.Radius;
            log(FormattableString.Invariant($"  meander belt on the lower course ({lower.Count} trunk nodes): off the course median {off[off.Length / 2] / 1000:F2} km, 95th percentile {off[(int)(off.Length * 0.95)] / 1000:F2} km, widest {off[^1] / 1000:F2} km, so a belt about {2 * off[(int)(off.Length * 0.95)] / 1000:F1} km wide; sinuosity {run / Math.Max(1, drawn):F2}; {inChannel} of them in the meandering channel ({(course.Meanders ? $"meanders at {course.River.MeanderAmplitude:F2} of the floor's half-width, {course.River.MeanderWavelength * map.Radius / 1000:F0} km wavelength" : "no meanders asked")})"));
        }

        log($"  mouth: estuary");
        // Its floodplain's still waters: the loops it has cut off and the side arms open to it.
        FloodplainWaters waters = MapRegions.For(map).FloodplainWaters;
        string Spread(IEnumerable<double> values)
        {
            double[] sorted = [.. values.Order()];
            return sorted.Length == 0 ? "none" : FormattableString.Invariant($"{sorted[0]:F0}-{sorted[^1]:F0} m, median {sorted[sorted.Length / 2]:F0} m");
        }

        FloodplainWater[] oxbows = [.. waters.Oxbows], backwaters = [.. waters.Backwaters];
        log(FormattableString.Invariant($"  floodplain waters: {oxbows.Length} oxbow lakes (loop length {Spread(oxbows.Select(w => w.Line[^1].Along))}, water width {Spread(oxbows.Select(w => 2 * w.Middle.HalfWidth))}), {backwaters.Length} backwaters (length {Spread(backwaters.Select(w => w.Line[^1].Along))})"));
        foreach (FloodplainWater water in waters.Waters)
            log(FormattableString.Invariant($"    {water.Kind} {water.Id} at ({water.Middle.X:F0}, {water.Middle.Z:F0}), {water.Line[^1].Along:F0} m long, {2 * water.Middle.HalfWidth:F0} m wide, {water.Depth:F1} m deep"));
        // The settlements the trunk carries (#11425 builds on it): the port at its mouth, and the towns on its reaches.
        HashSet<int> stem = [.. trunk.Stem.Select(reach => reach.Id)];
        IReadOnlyList<Settlement> settlements = Settlements.For(map);
        string port = settlements.FirstOrDefault(s => s.Kind == SettlementKind.Port) is Settlement p
            ? (p.Reach == trunk.Mouth.Id ? $"{p.Name}, at the trunk's mouth" : $"{p.Name}, on another river")
            : "none";
        log($"  port: {port}; towns on the trunk: {string.Join(", ", settlements.Where(s => s.Kind == SettlementKind.Town && stem.Contains(s.Reach)).Select(s => s.Name).DefaultIfEmpty("none"))}");
        if (picture is not null)
        {
            Draw(map, trunk, picture);
            Inset(map, trunk, Path.ChangeExtension(picture, null) + "-inset.ppm");
        }
        return 0;
    }

    /// <summary>The pixels a side of the picture.</summary>
    private const int Pixels = 1100;

    /// <summary>
    /// The walked rivers at canoe flow or more (blue, brighter with flow), the land by height (grey), the great river's basin
    /// (green tint), its drawn course (yellow) and the trunk (red), as a binary PPM.
    /// </summary>
    private static void Draw(WorldMap map, GreatRiverTrunk trunk, string path)
    {
        MapDrainage drainage = MapRegions.For(map).Drainage;
        MapGrid grid = drainage.Grid;
        double radius = map.Radius, cell = 2 * radius / Pixels;
        byte[] rgb = new byte[Pixels * Pixels * 3];
        Parallel.For(0, Pixels, row =>
        {
            for (int col = 0; col < Pixels; col++)
            {
                double x = -radius + ((col + 0.5) * cell), z = -radius + ((row + 0.5) * cell);
                double e = drainage.GroundAt(x, z);
                int o = ((row * Pixels) + col) * 3;
                if (e < GenerationConstants.WaterLevel) { (rgb[o], rgb[o + 1], rgb[o + 2]) = (20, 30, 70); continue; }
                byte g = (byte)Math.Clamp(60 + (e / 20), 60, 230);
                double basin = trunk.Course.BasinWeight(x / radius, z / radius);
                (rgb[o], rgb[o + 1], rgb[o + 2]) = (g, (byte)Math.Min(255, g + (40 * basin)), g);
            }
        });

        void Plot(double x, double z, byte r, byte g, byte b, int size = 1)
        {
            int col = (int)((x + radius) / cell), row = (int)((z + radius) / cell);
            for (int dz = -size + 1; dz < size; dz++)
            for (int dx = -size + 1; dx < size; dx++)
            {
                int c = col + dx, w = row + dz;
                if (c < 0 || w < 0 || c >= Pixels || w >= Pixels) continue;
                int o = ((w * Pixels) + c) * 3;
                (rgb[o], rgb[o + 1], rgb[o + 2]) = (r, g, b);
            }
        }

        foreach (Reach reach in drainage.Network.Reaches)
        {
            if (reach.Flow < RiverShaping.Waterways.CanoeFlow) continue;
            byte light = (byte)Math.Clamp(120 + (40 * Math.Log10(reach.Flow)), 120, 255);
            foreach (int node in reach.Nodes) Plot(grid.X(node), grid.Z(node), 40, (byte)(light - 40), light, reach.Flow >= RiverShaping.Waterways.BoatFlow ? 2 : 1);
        }

        foreach ((double u, double v) in trunk.Course.Points) Plot(u * radius, v * radius, 240, 220, 40);
        foreach (FloodplainWater water in MapRegions.For(map).FloodplainWaters.Waters)
            foreach (FloodplainWater.Point point in water.Line) Plot(point.X, point.Z, 250, 250, 250, 2);
        foreach (Reach reach in trunk.Stem)
            foreach (int node in reach.Nodes) Plot(grid.X(node), grid.Z(node), 230, 40, 40, 2);

        using FileStream file = File.Create(path);
        byte[] header = System.Text.Encoding.ASCII.GetBytes($"P6\n{Pixels} {Pixels}\n255\n");
        file.Write(header);
        file.Write(rgb);
    }

    /// <summary>The inset's side (m) and pixels: a window on the lower course, where the meanders are whole (#11435).</summary>
    private const double InsetMetres = 40_000;
    private const int InsetPixels = 1000;

    /// <summary>The share of the course the inset centres on.</summary>
    private const double InsetShare = 0.7;

    /// <summary>
    /// A close window on the trunk's lower course (#11435): the ground by height, the canoe rivers, the drawn course (yellow),
    /// the meandering channel laid for the trunk (orange), the floodplain waters (white) and the trunk's walked channel (red).
    /// </summary>
    private static void Inset(WorldMap map, GreatRiverTrunk trunk, string path)
    {
        MapDrainage drainage = MapRegions.For(map).Drainage;
        MapGrid grid = drainage.Grid;
        double radius = map.Radius, cell = InsetMetres / InsetPixels;
        GreatRiverCourse course = trunk.Course;
        int at = Math.Clamp((int)(course.Points.Count * InsetShare), 0, course.Points.Count - 1);
        double cx = course.Points[at].X * radius, cz = course.Points[at].Z * radius, x0 = cx - (InsetMetres / 2), z0 = cz - (InsetMetres / 2);
        byte[] rgb = new byte[InsetPixels * InsetPixels * 3];
        double low = drainage.GroundAt(cx, cz);
        Parallel.For(0, InsetPixels, row =>
        {
            for (int col = 0; col < InsetPixels; col++)
            {
                double x = x0 + ((col + 0.5) * cell), z = z0 + ((row + 0.5) * cell);
                double e = drainage.GroundAt(x, z);
                int o = ((row * InsetPixels) + col) * 3;
                if (e < GenerationConstants.WaterLevel) { (rgb[o], rgb[o + 1], rgb[o + 2]) = (20, 30, 70); continue; }
                byte g = (byte)Math.Clamp(120 + ((e - low) * 8), 10, 245);
                (rgb[o], rgb[o + 1], rgb[o + 2]) = (g, (byte)Math.Min(255, g + 20), g);
            }
        });

        void Plot(double x, double z, byte r, byte g, byte b, int size = 1)
        {
            int col = (int)((x - x0) / cell), row = (int)((z - z0) / cell);
            for (int dz = -size + 1; dz < size; dz++)
            for (int dx = -size + 1; dx < size; dx++)
            {
                int c = col + dx, w = row + dz;
                if (c < 0 || w < 0 || c >= InsetPixels || w >= InsetPixels) continue;
                int o = ((w * InsetPixels) + c) * 3;
                (rgb[o], rgb[o + 1], rgb[o + 2]) = (r, g, b);
            }
        }

        foreach (int r in drainage.ReachesWithin(x0, z0, x0 + InsetMetres, z0 + InsetMetres))
            if (drainage.Network.Reaches[r].Flow >= RiverShaping.Waterways.CanoeFlow)
                foreach (RiverPoint point in drainage.ShapedReach(r)) Plot(point.X, point.Z, 60, 110, 200, 2);
        foreach ((double u, double v) in course.Points) Plot(u * radius, v * radius, 240, 220, 40, 2);
        foreach ((double u, double v) in course.Channel) Plot(u * radius, v * radius, 250, 150, 30, 2);
        foreach (FloodplainWater water in MapRegions.For(map).FloodplainWaters.Waters)
            foreach (FloodplainWater.Point point in water.Line) Plot(point.X, point.Z, 250, 250, 250, 3);
        foreach (Reach reach in trunk.Stem)
            foreach (RiverPoint point in drainage.ShapedReach(reach.Id)) Plot(point.X, point.Z, 230, 40, 40, 3);

        using FileStream file = File.Create(path);
        file.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{InsetPixels} {InsetPixels}\n255\n"));
        file.Write(rgb);
    }
}
