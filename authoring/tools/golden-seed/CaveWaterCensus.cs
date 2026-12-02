using System.Globalization;
using System.Text;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// How the planned cave systems' water stands against the walked rivers (#11330): for every system, its base level beside the
/// river nodes within the base level's reach, and for every resurgence, where it comes out against the water there and the
/// nearest river; and, when the whole continent is read, every sink of the drainage beside the mouth that takes it
/// (cave-sinks.tsv), failing where a sink has none (R11330-1). Plan only. Writes cave-water.tsv (a row a system) into the export
/// folder and logs the summary.
/// </summary>
internal static class CaveWaterCensus
{
    /// <summary>The reach a system's base level is looked for in (the plan's farthest base probe).</summary>
    private const double ReachMetres = 1_400;

    /// <summary>A river farther off must stand lower by this much a metre to count as the base level (the plan's rule).</summary>
    private const double FallPerMetre = 0.01;

    /// <summary>How far along a system's axis past its lowest level the ground is followed down to the stream, and the headroom that counts as daylight.</summary>
    private const double AxisSearchMetres = 1_500, DaylightMetres = 4.5;

    private sealed record Row(string Id, UndergroundStyle Style, int Levels, bool ReachesBase, bool CanyonBase, double X, double Z, double Ground,
        double BaseY, double Moisture, double Discharge,
        RiverNode? Nearest, double NearestFlow, RiverNode? Lowest, double LowestFlow,
        bool Resurgence, double OutX, double OutZ, double OutY, double Tendril, double WaterAtOut, RiverNode? RiverAtOut, double RiverAtOutFlow, bool Sinkhole,
        double FaceX, double FaceZ, double CoverAtFace, double AxisOut, double RiverAhead, double RiverAside,
        int BaseReach, bool BaseStandingWater, double BaseX, double BaseZ, double BaseFlow, int Boxes, string Mouths, RiverNode? RiverAtBase,
        UndergroundSpring? Spring, double SpringGround, double SpringWater, double SpringFromFace, bool Swallet, bool BaseDry, double SwalletWater);

    internal static int Run(TerrainRecipe recipe, WorldMap map, string output, int workers, int every, Action<string> log)
    {
        if (recipe.Regions is not MapRegions regions || recipe.Underground is not PlannedUnderground underground)
        {
            log("cave water: this world has no regions or no planned underground");
            return 1;
        }

        MapDrainage drainage = regions.Drainage;
        UndergroundPlanner planner = underground.Planner;
        int half = (int)Math.Ceiling((map.Radius - (MapRegions.TileSpacing * 0.5)) / MapRegions.TileSpacing), side = (half * 2) + 1;
        List<Row> rows = [];
        object gate = new();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int row = 0; row < side; row++)
        {
            if (row % every != 0) continue;
            int tz = row - half;
            Parallel.For(0, side, new ParallelOptions { MaxDegreeOfParallelism = workers }, col =>
            {
                if (col % every != 0) return;
                int tx = col - half;
                List<Row> mine = [];
                foreach (UndergroundSite site in planner.Skeleton(tx, tz).Sites)
                {
                    if (planner.SystemAt(site) is UndergroundSystem system) mine.Add(Read(system, drainage, recipe));
                }

                lock (gate) rows.AddRange(mine);
            });
            log(FormattableString.Invariant($"  row {row + 1}/{side}: {rows.Count} systems, {clock.Elapsed.TotalSeconds:F0} s"));
        }

        // Every sink to the mouth that takes it (R11330-1), when the whole continent was read: a sink with none fails the census.
        int unaccounted = 0;
        if (every == 1)
        {
            int count = planner.Sinks.Count;
            (bool Held, string What)[] accounts = new (bool, string)[count];
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = workers }, i => accounts[i] = SinkChecks.Account(planner, i));
            int own = accounts.Count(a => a.Held && a.What.Contains("own sinkhole", StringComparison.Ordinal));
            double[] runs = [.. Enumerable.Range(0, count).Where(i => accounts[i].Held && planner.ConnectionOf(i)?.Passage is not null).Select(i => (double)planner.ConnectionOf(i)!.Passage!.TendrilMetres).OrderBy(m => m)];
            unaccounted = accounts.Count(a => !a.Held);
            log(FormattableString.Invariant($"  sinks: {count}; into their own system's sinkhole {own}, by a passage to the nearest box {runs.Length} (median {(runs.Length > 0 ? runs[runs.Length / 2] : 0):F0} m, longest {(runs.Length > 0 ? runs[^1] : 0):F0} m), unaccounted {unaccounted}"));
            foreach (int i in Enumerable.Range(0, count).Where(i => !accounts[i].Held).Take(10))
            {
                log(FormattableString.Invariant($"    UNACCOUNTED sink {i} at ({planner.Sinks[i].X:F0}, {planner.Sinks[i].Z:F0}) {accounts[i].What}"));
            }

            using StreamWriter sinkTable = new(Path.Combine(Directory.CreateDirectory(output).FullName, "cave-sinks.tsv"));
            sinkTable.WriteLine("sink\tx\tz\treach\theld\thow");
            for (int i = 0; i < count; i++)
            {
                sinkTable.WriteLine(string.Join('\t', i, N(planner.Sinks[i].X), N(planner.Sinks[i].Z), planner.Sinks[i].Reach, accounts[i].Held ? 1 : 0, accounts[i].What));
            }
        }

        rows.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        Directory.CreateDirectory(output);
        string path = Path.Combine(output, "cave-water.tsv");
        File.WriteAllText(path, Table(rows));
        Summarise(rows, map, log);
        log($"wrote {path}");
        return unaccounted == 0 ? 0 : 1;
    }

    private static Row Read(UndergroundSystem system, MapDrainage drainage, TerrainRecipe recipe)
    {
        double flowOf(RiverNode? node) => node is RiverNode n ? drainage.Network.Reaches[n.Reach].Flow : double.NaN;
        RiverNode? nearest = null, lowest = null;
        foreach (RiverNode node in drainage.RiverNodesWithin(system.AnchorX, system.AnchorZ, ReachMetres))
        {
            if (nearest is not RiverNode near || node.Distance < near.Distance) nearest = node;
            // The plan's rule for a base level: lower than the ground by more than a stream falls over the way to it.
            if (node.Surface >= system.GroundElevation - (node.Distance * FallPerMetre)) continue;
            if (lowest is not RiverNode low || node.Surface + (node.Distance * FallPerMetre) < low.Surface + (low.Distance * FallPerMetre)) lowest = node;
        }

        UndergroundMouth? spring = system.Mouths.FirstOrDefault(m => m.Kind == UndergroundMouthKind.Resurgence);
        RiverNode? atOut = null;
        double waterAtOut = double.NaN;
        if (spring is not null)
        {
            waterAtOut = recipe.WaterSurfaceAt((long)Math.Floor(spring.WorldX), (long)Math.Floor(spring.WorldZ));
            foreach (RiverNode node in drainage.RiverNodesWithin(spring.WorldX, spring.WorldZ, ReachMetres))
            {
                if (atOut is not RiverNode near || node.Distance < near.Distance) atOut = node;
            }
        }

        // The lowest level's front face, and how far along the system's axis the ground first comes down to its stream.
        (int sx, int sz) = system.Section?.Axis switch
        {
            UndergroundFace.PosX => (1, 0),
            UndergroundFace.NegX => (-1, 0),
            UndergroundFace.PosZ => (0, 1),
            _ => (0, -1),
        };
        int lowestLevel = system.Boxes.Min(b => b.GridY);
        UndergroundBox front = system.Boxes.Where(b => b.GridY == lowestLevel).MaxBy(b => (b.GridX * sx) + (b.GridZ * sz))!;
        double halfX = front.ChunksX * 8.0, halfZ = front.ChunksZ * 8.0;
        double faceX = front.OriginX + halfX + (sx * halfX), faceZ = front.OriginZ + halfZ + (sz * halfZ);
        double coverAtFace = recipe.ContinuousHeightAt((long)Math.Floor(faceX), (long)Math.Floor(faceZ)) - system.BaseLevelY;
        double axisOut = double.NaN;
        for (double s = 0; s <= AxisSearchMetres; s += 4)
        {
            if (recipe.ContinuousHeightAt((long)Math.Floor(faceX + (sx * s)), (long)Math.Floor(faceZ + (sz * s))) <= system.BaseLevelY + DaylightMetres)
            {
                axisOut = s;
                break;
            }
        }

        double riverAhead = double.NaN, riverAside = double.NaN;
        if (lowest is RiverNode river)
        {
            riverAhead = ((river.X - faceX) * sx) + ((river.Z - faceZ) * sz);
            riverAside = Math.Abs(((river.X - faceX) * sz) + ((river.Z - faceZ) * sx));
        }

        return new Row(system.Id, system.Style, system.Levels, system.ReachesBaseLevel, system.CanyonBase, system.AnchorX, system.AnchorZ, system.GroundElevation,
            system.BaseLevelY, system.Moisture, system.Discharge, nearest, flowOf(nearest), lowest, flowOf(lowest),
            spring is not null, spring?.WorldX ?? double.NaN, spring?.WorldZ ?? double.NaN, spring?.WorldY ?? double.NaN, spring?.TendrilMetres ?? double.NaN,
            waterAtOut, atOut, flowOf(atOut), system.Mouths.Any(m => m.Kind == UndergroundMouthKind.Sinkhole),
            faceX, faceZ, coverAtFace, axisOut, riverAhead, riverAside,
            system.BaseReach, system.BaseStandingWater, system.BaseX, system.BaseZ, system.BaseReach >= 0 ? drainage.Network.Reaches[system.BaseReach].Flow : double.NaN,
            system.Boxes.Count, string.Concat(system.Mouths.Select(m => m.Kind.ToString()[0])),
            drainage.RiverNodesWithin(system.BaseX, system.BaseZ, ReachMetres).Select(n => (RiverNode?)n).MinBy(n => n!.Value.Distance),
            system.Spring,
            system.Spring is UndergroundSpring s1 ? recipe.ContinuousHeightAt((long)Math.Floor(s1.X), (long)Math.Floor(s1.Z)) : double.NaN,
            system.Spring is UndergroundSpring s2 ? recipe.WaterSurfaceAt((long)Math.Floor(s2.X), (long)Math.Floor(s2.Z)) : double.NaN,
            system.Spring is UndergroundSpring s3 ? Math.Sqrt(((s3.X - faceX) * (s3.X - faceX)) + ((s3.Z - faceZ) * (s3.Z - faceZ))) : double.NaN,
            system.Mouths.Any(m => m.Swallet),
            system.BaseReach >= 0 && drainage.RiverNodesWithin(system.BaseX, system.BaseZ, 1).Any(n => n.Dry),
            // The water standing where a swallet opens, over the ground there: the stream should have given out.
            system.Mouths.FirstOrDefault(m => m.Swallet) is UndergroundMouth hole
                ? recipe.WaterSurfaceAt((long)Math.Floor(hole.WorldX), (long)Math.Floor(hole.WorldZ)) - recipe.ContinuousHeightAt((long)Math.Floor(hole.WorldX), (long)Math.Floor(hole.WorldZ))
                : double.NaN);
    }

    private static string Table(List<Row> rows)
    {
        StringBuilder text = new();
        text.AppendLine("id\tstyle\tlevels\treachesBase\tcanyonBase\tx\tz\tground\tbaseY\tmoisture\tdischarge\tnearDist\tnearSurface\tnearFlow\tlowDist\tlowSurface\tlowFlow\tresurgence\toutX\toutZ\toutY\ttendril\twaterAtOut\toutRiverDist\toutRiverSurface\toutRiverFlow\tsinkhole\tfaceX\tfaceZ\tcoverAtFace\taxisOut\triverAhead\triverAside\tbaseReach\tbaseStanding\tbaseX\tbaseZ\tbaseFlow\tboxes\tmouths\tbaseRiverDist\tbaseRiverSurface\tspring\tspringX\tspringZ\tspringY\tspringGround\tspringWater\tspringFromFace\tswallet\tbaseDry\tswalletWater");
        foreach (Row r in rows)
        {
            text.AppendLine(string.Join('\t', r.Id, r.Style, r.Levels, r.ReachesBase ? 1 : 0, r.CanyonBase ? 1 : 0, N(r.X), N(r.Z), N(r.Ground), N(r.BaseY), N(r.Moisture, 3), N(r.Discharge, 2),
                N(r.Nearest?.Distance), N(r.Nearest?.Surface), N(r.NearestFlow, 2), N(r.Lowest?.Distance), N(r.Lowest?.Surface), N(r.LowestFlow, 2),
                r.Resurgence ? 1 : 0, N(r.OutX), N(r.OutZ), N(r.OutY), N(r.Tendril), N(r.WaterAtOut), N(r.RiverAtOut?.Distance), N(r.RiverAtOut?.Surface), N(r.RiverAtOutFlow, 2), r.Sinkhole ? 1 : 0,
                N(r.FaceX), N(r.FaceZ), N(r.CoverAtFace), N(r.AxisOut), N(r.RiverAhead), N(r.RiverAside),
                r.BaseReach, r.BaseStandingWater ? 1 : 0, N(r.BaseX), N(r.BaseZ), N(r.BaseFlow, 2), r.Boxes, r.Mouths, N(r.RiverAtBase?.Distance), N(r.RiverAtBase?.Surface),
                r.Spring is null ? string.Empty : r.Spring.Mouth >= 0 ? r.Spring.Kind + "+mouth" : r.Spring.Kind.ToString(), N(r.Spring?.X), N(r.Spring?.Z), N(r.Spring?.Y), N(r.SpringGround), N(r.SpringWater), N(r.SpringFromFace),
                r.Swallet ? 1 : 0, r.BaseDry ? 1 : 0, N(r.SwalletWater, 2)));
        }

        return text.ToString();
    }

    private static string N(double? value, int digits = 1) =>
        value is double v && double.IsFinite(v) ? Math.Round(v, digits).ToString(CultureInfo.InvariantCulture) : string.Empty;

    private static void Summarise(List<Row> rows, WorldMap map, Action<string> log)
    {
        int n = rows.Count;
        if (n == 0)
        {
            log("cave water: no systems");
            return;
        }

        string Share(int count, int of) => of == 0 ? "-" : FormattableString.Invariant($"{count} ({100.0 * count / of:F0}%)");
        static double Median(IEnumerable<double> values)
        {
            double[] sorted = [.. values.Where(double.IsFinite).OrderBy(v => v)];
            return sorted.Length == 0 ? double.NaN : sorted[sorted.Length / 2];
        }

        log(FormattableString.Invariant($"cave water: seed={map.Configuration.Seed} size={map.Configuration.Size} generator={map.Configuration.GeneratorVersion}, {n} systems"));
        log($"  base level read from: a walked river {Share(rows.Count(r => r.BaseReach >= 0), n)}, standing water {Share(rows.Count(r => r.BaseStandingWater), n)}, a canyon's floor {Share(rows.Count(r => r.CanyonBase), n)}, the ground {Share(rows.Count(r => r.BaseReach < 0 && !r.BaseStandingWater && !r.CanyonBase), n)}");
        log(FormattableString.Invariant($"  relief (anchor ground less base level): median {Median(rows.Select(r => r.Ground - r.BaseY)):F0} m; levels {string.Join(", ", rows.GroupBy(r => r.Levels).OrderBy(g => g.Key).Select(g => $"{g.Key}: {g.Count()}"))}; boxes {rows.Sum(r => r.Boxes)}"));
        log($"  mouths: hillside {rows.Sum(r => r.Mouths.Count(c => c == 'H'))}, cliff {rows.Sum(r => r.Mouths.Count(c => c == 'C'))}, resurgence {rows.Sum(r => r.Mouths.Count(c => c == 'R'))}, sinkhole {rows.Sum(r => r.Mouths.Count(c => c == 'S'))}; systems with a sinkhole only {Share(rows.Count(r => r.Mouths == "S"), n)}");
        log($"  a river node within {ReachMetres:F0} m of the anchor: {Share(rows.Count(r => r.Nearest is not null), n)}; one low enough to be a base level: {Share(rows.Count(r => r.Lowest is not null), n)}");
        List<Row> withLow = [.. rows.Where(r => r.Lowest is not null && !r.CanyonBase)];
        log(FormattableString.Invariant($"  of {withLow.Count} with such a river (canyon bases apart): the plan's base level less the river's surface, median {Median(withLow.Select(r => r.BaseY - r.Lowest!.Value.Surface)):F1} m"));
        log($"    base level more than 5 m below the river: {Share(withLow.Count(r => r.BaseY < r.Lowest!.Value.Surface - 5), withLow.Count)}; within 5 m: {Share(withLow.Count(r => Math.Abs(r.BaseY - r.Lowest!.Value.Surface) <= 5), withLow.Count)}; more than 5 m above: {Share(withLow.Count(r => r.BaseY > r.Lowest!.Value.Surface + 5), withLow.Count)}");
        log(FormattableString.Invariant($"    that river: median {Median(withLow.Select(r => r.Lowest!.Value.Distance)):F0} m off, median flow {Median(withLow.Select(r => r.LowestFlow)):F2} m3/s"));
        log($"  systems reaching their base level: {Share(rows.Count(r => r.ReachesBase), n)}; with a resurgence: {Share(rows.Count(r => r.Resurgence), n)}; canyon bases: {Share(rows.Count(r => r.CanyonBase), n)}");
        List<Row> springs = [.. rows.Where(r => r.Resurgence)];
        log($"  resurgences that come out under water: {Share(springs.Count(r => r.WaterAtOut > r.OutY + 0.5), springs.Count)}");
        List<Row> nearRiver = [.. springs.Where(r => r.RiverAtOut is not null)];
        log(FormattableString.Invariant($"  resurgences with a river node within {ReachMetres:F0} m: {Share(nearRiver.Count, springs.Count)}; median {Median(nearRiver.Select(r => r.RiverAtOut!.Value.Distance)):F0} m off, coming out {Median(nearRiver.Select(r => r.OutY - r.RiverAtOut!.Value.Surface)):F1} m above its water (median)"));
        log($"    within 150 m of it: {Share(nearRiver.Count(r => r.RiverAtOut!.Value.Distance <= 150), springs.Count)}; 150-400 m: {Share(nearRiver.Count(r => r.RiverAtOut!.Value.Distance is > 150 and <= 400), springs.Count)}; farther: {Share(nearRiver.Count(r => r.RiverAtOut!.Value.Distance > 400), springs.Count)}");
        List<Row> sprung = [.. rows.Where(r => r.Spring is not null)];
        log($"  springs: {Share(sprung.Count, n)}; on a river's bank {sprung.Count(r => r.Spring!.Kind == UndergroundSpringKind.RiverBank)}, on low ground {sprung.Count(r => r.Spring!.Kind == UndergroundSpringKind.Ground)}, on a canyon's floor {sprung.Count(r => r.Spring!.Kind == UndergroundSpringKind.CanyonFloor)}; with a way in {sprung.Count(r => r.Spring!.Mouth >= 0)}");
        if (sprung.Count > 0)
        {
            log(FormattableString.Invariant($"    from the lowest level's face: median {Median(sprung.Select(r => r.SpringFromFace)):F0} m; the ground there stands {Median(sprung.Select(r => r.SpringGround - r.Spring!.Y)):F1} m over the spring (median); under water {sprung.Count(r => r.SpringWater > r.SpringGround + 0.3)}"));
        }

        List<Row> swallets = [.. rows.Where(r => r.Swallet)];
        log($"  systems seated at a sink, a stream running into their sinkhole: {Share(swallets.Count, n)}; running {swallets.Count(r => r.Style == UndergroundStyle.ActiveRiver)}, frozen {swallets.Count(r => r.Style == UndergroundStyle.Ice)}; with a spring {swallets.Count(r => r.Spring is not null)}; water still standing over the hole {swallets.Count(r => r.SwalletWater > 0.05)}");
        log($"  systems whose base level is a dry bed: {Share(rows.Count(r => r.BaseDry), n)}; of them with a spring at the rising below {rows.Count(r => r.BaseDry && r.Spring is not null)}");

        foreach (IGrouping<UndergroundStyle, Row> style in rows.GroupBy(r => r.Style).OrderBy(g => g.Key))
        {
            log(FormattableString.Invariant($"  {style.Key,-11} {style.Count(),6} systems, a base-level river for {100.0 * style.Count(r => r.Lowest is not null) / style.Count():F0}%, median anchor discharge {Median(style.Select(r => r.Discharge)):F1}"));
        }
    }
}
