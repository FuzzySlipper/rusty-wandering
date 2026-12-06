using System.Globalization;
using CraftSurvive.Game.Modules.WorldGen;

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
        if (picture is not null) Draw(map, trunk, picture);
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
            if (reach.Flow < WaterNetwork.CanoeFlow) continue;
            byte light = (byte)Math.Clamp(120 + (40 * Math.Log10(reach.Flow)), 120, 255);
            foreach (int node in reach.Nodes) Plot(grid.X(node), grid.Z(node), 40, (byte)(light - 40), light, reach.Flow >= WaterNetwork.BoatFlow ? 2 : 1);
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
}
