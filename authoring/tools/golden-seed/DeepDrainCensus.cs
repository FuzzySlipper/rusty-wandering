using System.Globalization;
using System.Text;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// The limestone's deep drains (#11290): the world's drain plan (<see cref="DeepDrainPlan"/>) as the game makes it, its drains,
/// their outlets, depth, sumps and the sites they join, and the towers' gates against them. With --systems, every planned system
/// against the drains: whether its site joined, and how the floor the plan estimated for it from the cheap layer stands against
/// the floor it was built with. Writes deep-drains/ into the export folder: the field's rasters for the map, the carved conduit,
/// and a row a drain and a system.
/// </summary>
internal static class DeepDrainCensus
{
    internal static int Run(TerrainRecipe recipe, WorldMap map, string output, int workers, bool systems, int every, Action<string> log)
    {
        if (recipe.Regions is not MapRegions regions || recipe.Underground is not PlannedUnderground underground)
        {
            log("deep drains: this world has no regions or no planned underground");
            return 1;
        }

        MapDrainage drainage = regions.Drainage;
        UndergroundPlanner planner = underground.Planner;
        string folder = Directory.CreateDirectory(Path.Combine(output, "deep-drains")).FullName;
        log(FormattableString.Invariant($"deep drains: seed={map.Configuration.Seed} size={map.Configuration.Size}; lattice {drainage.Grid.Side}^2 at {drainage.Grid.Spacing:F0} m"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        UndergroundSite[] sites = [.. planner.AllSites()];
        log(FormattableString.Invariant($"  skeletons: {sites.Length} sites, {clock.Elapsed.TotalSeconds:F1} s"));
        DeepDrainPlan plan = DeepDrainPlan.Build(map, drainage, sites, planner.Coarseness, DeepDrainRecipe.Default, keepField: true);
        DeepDrainField field = plan.Field!;
        log(FormattableString.Invariant($"  plan: {plan.Milliseconds:F0} ms (field {field.Milliseconds:F0} ms); limestone {field.Level.Count(float.IsFinite) * field.Grid.Spacing * field.Grid.Spacing / 1e6:F0} km2"));
        Summarise(plan, drainage, log, folder);
        WriteRasters(field, drainage, folder);
        Towers(map, plan, log);
        int result = Checks(plan, planner, log);
        Resurgences(planner, folder, log);
        Underways(underground, log);
        if (systems && Systems(map, planner, plan, folder, workers, every, log) > 0) result = 1;
        log($"wrote {folder}");
        return result;
    }

    private static void Summarise(DeepDrainPlan plan, MapDrainage drainage, Action<string> log, string folder)
    {
        IReadOnlyList<DeepDrain> drains = plan.Drains;
        double cover = plan.Recipe.CoverMetres;
        int joined = drains.Sum(d => d.Joins.Count);
        log(FormattableString.Invariant($"drains: {drains.Count}, joining {joined} sites (median {Q(drains.Select(d => (double)d.Joins.Count), 0.5):F0}, {drains.Count(d => d.Joins.Count == DeepDrainPlan.MostJoins)} at the cap of {DeepDrainPlan.MostJoins}); carved {drains.Sum(d => d.CarvedMetres) / 1000:F0} km (median {Q(drains.Select(d => d.CarvedMetres / 1000.0), 0.5):F1} km, 90% {Q(drains.Select(d => d.CarvedMetres / 1000.0), 0.9):F1}, longest {(drains.Count > 0 ? drains.Max(d => d.CarvedMetres) / 1000 : 0):F1})"));
        if (drains.Count == 0) return;
        log(FormattableString.Invariant($"  rock over the deepest point: median {Q(drains.Select(d => (double)d.DeepestCover), 0.5):F0} m, 90% {Q(drains.Select(d => (double)d.DeepestCover), 0.9):F0}, most {drains.Max(d => d.DeepestCover):F0}"));
        log(FormattableString.Invariant($"  outlets: {string.Join(", ", drains.GroupBy(d => d.Kind).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"))}; flow out median {Q(drains.Select(d => (double)d.Flow), 0.5):F2} m3/s, most {drains.Max(d => d.Flow):F1}"));
        log(FormattableString.Invariant($"  joined sites' estimated floor above the drain: median {Q(drains.SelectMany(d => d.Joins).Select(j => (double)(j.EstimatedFloor - j.Level)), 0.5):F0} m; along the drain from the outlet median {Q(drains.SelectMany(d => d.Joins).Select(j => j.AlongMetres / 1000.0), 0.5):F1} km, most {drains.SelectMany(d => d.Joins).Max(j => j.AlongMetres) / 1000:F1}"));

        // Sumps: carved nodes under less than the cover, by whether the run reaches the outlet.
        int sumps = 0, outletSumps = 0;
        double sumpMetres = 0;
        foreach (DeepDrain d in drains)
        {
            foreach (int n in d.Nodes)
            {
                plan.Carved(n, out float level, out int next, out _);
                if (drainage.ElevationAt(n) - level >= cover) continue;
                if (next >= 0) sumpMetres += plan.Grid.Spacing;
                bool endsHere = next < 0 || !plan.Carved(next, out float nextLevel, out _, out _) || drainage.ElevationAt(next) - nextLevel >= cover;
                if (!endsHere) continue;
                sumps++;
                if (next < 0) outletSumps++;
            }
        }

        log(FormattableString.Invariant($"  sumps (under less than {cover:F0} m of rock): {sumps}, {outletSumps} of them at the outlet; about {sumpMetres / 1000:F0} km"));

        StringBuilder table = new("drain\toutlet_x\toutlet_z\tkind\toutlet_level\tgathered_km2\tflow\tjoins\tcarved_km\tdeepest_cover\n");
        StringBuilder carved = new("drain\tx\tz\tlevel\tnext_x\tnext_z\n");
        foreach (DeepDrain d in drains)
        {
            table.AppendLine(string.Join('\t', d.Id, N(d.OutletX), N(d.OutletZ), d.Kind, N(d.OutletLevel), N(d.GatheredSquareKilometres, 2), N(d.Flow, 2), d.Joins.Count, N(d.CarvedMetres / 1000, 2), N(d.DeepestCover)));
            foreach (int n in d.Nodes)
            {
                plan.Carved(n, out float level, out int next, out _);
                if (next >= 0) carved.AppendLine(string.Join('\t', d.Id, N(plan.Grid.X(n)), N(plan.Grid.Z(n)), N(level), N(plan.Grid.X(next)), N(plan.Grid.Z(next))));
            }
        }

        File.WriteAllText(Path.Combine(folder, "drains.tsv"), table.ToString());
        File.WriteAllText(Path.Combine(folder, "carved.tsv"), carved.ToString());
    }

    /// <summary>
    /// The plan's invariants: every joined site's node is carved and on its drain; every carved node runs down to its drain's
    /// outlet through carved nodes, its floor never rising downstream; and the game's own plan is the same plan.
    /// </summary>
    private static int Checks(DeepDrainPlan plan, UndergroundPlanner planner, Action<string> log)
    {
        int faults = 0;
        foreach (DeepDrain d in plan.Drains)
        {
            foreach (DeepDrainJoin j in d.Joins)
            {
                if (!plan.Carved(j.Node, out _, out _, out int drain) || drain != d.Id || plan.JoinOf(j.SiteId) != j) faults++;
            }

            foreach (int n in d.Nodes)
            {
                plan.Carved(n, out float level, out int next, out _);
                if (next < 0)
                {
                    if (n != d.Outlet) faults++;
                    continue;
                }

                if (!plan.Carved(next, out float below, out _, out int drain) || drain != d.Id || below > level) faults++;
            }
        }

        DeepDrainPlan? game = planner.Drains;
        bool same = game is not null && game.Drains.Count == plan.Drains.Count
            && game.Drains.Zip(plan.Drains).All(p => p.First.Outlet == p.Second.Outlet && p.First.Nodes.SequenceEqual(p.Second.Nodes) && p.First.Joins.SequenceEqual(p.Second.Joins));
        log(FormattableString.Invariant($"  checks: {faults} faults; the game's plan {(same ? "is the same" : "DIFFERS")}"));
        return faults == 0 && same ? 0 : 1;
    }

    /// <summary>
    /// The drains' resurgences (#11290) as the game makes them: how many rise from a grotto, in a rise pool or unseen, and none
    /// with no dry bank; their sizes; and resurgences.tsv.
    /// </summary>
    private static void Resurgences(UndergroundPlanner planner, string folder, Action<string> log)
    {
        if (planner.Drains is not DeepDrainPlan plan) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        UndergroundSpring?[] risings = new UndergroundSpring?[plan.Drains.Count];
        Parallel.For(0, risings.Length, i => risings[i] = planner.Resurgence(i));
        int unseen = plan.Drains.Count(d => d.Kind is DeepDrainOutletKind.Lake or DeepDrainOutletKind.Sea);
        int grotto = risings.Count(r => r?.Grotto is not null), pool = risings.Count(r => r is { Grotto: null });
        int missing = plan.Drains.Count(d => d.Kind is DeepDrainOutletKind.River or DeepDrainOutletKind.Contact && risings[d.Id] is null);
        UndergroundSpring[] made = [.. risings.OfType<UndergroundSpring>()];
        log(FormattableString.Invariant($"resurgences: from a grotto {grotto}, in a rise pool {pool}, unseen under a lake or the sea {unseen}, no dry bank {missing}; size median {Q(made.Select(r => (double)r.Scale), 0.5):F2}, most {(made.Length > 0 ? made.Max(r => r.Scale) : 0):F2}; runnel median {Q(made.Select(r => (double)r.Runnel.Count), 0.5):F0} points ({clock.Elapsed.TotalSeconds:F1} s)"));
        StringBuilder table = new("drain\toutlet\tflow\tx\tz\ty\tkind\tgrotto\tscale\trunnel\n");
        foreach (DeepDrain d in plan.Drains)
        {
            UndergroundSpring? r = risings[d.Id];
            table.AppendLine(string.Join('\t', d.Id, d.Kind, N(d.Flow, 2), N(r?.X ?? double.NaN), N(r?.Z ?? double.NaN), N(r?.Y ?? double.NaN), r?.Kind.ToString() ?? "", r?.Grotto is null ? 0 : 1,
                N(r?.Scale ?? double.NaN, 2), r?.Runnel.Count ?? 0));
        }

        File.WriteAllText(Path.Combine(folder, "resurgences.tsv"), table.ToString());
    }

    /// <summary>The towers' underways as the game plans them (#11290): to a system, or, where none is met, to a deep drain.</summary>
    private static void Underways(PlannedUnderground underground, Action<string> log)
    {
        foreach (PlannedUnderground.PlacedTower placed in underground.Towers)
        {
            TowerUnderway? way = underground.Underway(placed).Way;
            log(way is null
                ? $"  {placed.Tower.Id} underway: none"
                : FormattableString.Invariant($"  {placed.Tower.Id} underway: {way.LengthMetres / 1000:F1} km to {(way.Drain >= 0 ? $"deep drain {way.Drain}" : way.SystemId)}, from {way.Exit.Y:F0} m to {way.Approach.Y:F0} m"));
        }
    }

    /// <summary>The towers' gates against the carved drains: the nearest within 20 km and its floor against the ground floor's.</summary>
    private static void Towers(WorldMap map, DeepDrainPlan plan, Action<string> log)
    {
        const double Reach = 20_000;
        foreach (TowerInterior tower in TowerInteriors.For(map))
        {
            int best = -1;
            double bestDistance = double.MaxValue;
            foreach (int n in plan.CarvedNear(tower.Gate.X - Reach, tower.Gate.Z - Reach, tower.Gate.X + Reach, tower.Gate.Z + Reach))
            {
                double d = Math.Sqrt(((plan.Grid.X(n) - tower.Gate.X) * (plan.Grid.X(n) - tower.Gate.X)) + ((plan.Grid.Z(n) - tower.Gate.Z) * (plan.Grid.Z(n) - tower.Gate.Z)));
                if (d < bestDistance) (best, bestDistance) = (n, d);
            }

            if (best < 0 || bestDistance > Reach)
            {
                log(FormattableString.Invariant($"  {tower.Id}: ground floor {tower.GroundFloorY:F0}; no drain within 20 km"));
                continue;
            }

            plan.Carved(best, out float level, out _, out int drain);
            log(FormattableString.Invariant($"  {tower.Id}: ground floor {tower.GroundFloorY:F0}; nearest drain {drain} {bestDistance / 1000:F1} km off, its floor {level:F0} ({level - tower.GroundFloorY:+0;-0} m)"));
        }
    }

    private sealed record SystemRow(string Id, UndergroundStyle Style, int Levels, double X, double Z, double Floor, double Estimated, bool Spring, string? Network,
        int Drain, double Drop);

    /// <returns>The faults: joined systems that still have a spring of their own (the drain takes their water).</returns>
    private static int Systems(WorldMap map, UndergroundPlanner planner, DeepDrainPlan plan, string folder, int workers, int every, Action<string> log)
    {
        int faults = 0;
        int half = (int)Math.Ceiling((map.Radius - (MapRegions.TileSpacing * 0.5)) / MapRegions.TileSpacing), side = (half * 2) + 1;
        MapDrainage drainage = MapRegions.For(map).Drainage;
        List<SystemRow> rows = [];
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
                List<SystemRow> mine = [];
                foreach (UndergroundSite site in planner.Skeleton(tx, tz).Sites)
                {
                    if (planner.SystemAt(site) is not UndergroundSystem system) continue;
                    DeepDrainJoin? join = plan.JoinOf(system.Id);
                    double estimated = DeepDrainPlan.EstimatedFloor(map, drainage, planner.Coarseness, site.X, site.Z);
                    mine.Add(new SystemRow(system.Id, system.Style, system.Levels, system.AnchorX, system.AnchorZ, system.FloorY, estimated, system.Spring is not null,
                        system.NetworkId, join?.Drain ?? -1, join is null ? double.NaN : system.FloorY - join.Level));
                }

                lock (gate) rows.AddRange(mine);
            });
            if (row % 5 == 4) log(FormattableString.Invariant($"  row {row + 1}/{side}: {rows.Count} systems, {clock.Elapsed.TotalSeconds:F0} s"));
        }

        rows.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        double[] error = [.. rows.Select(r => r.Estimated - r.Floor)];
        log(FormattableString.Invariant($"systems: {rows.Count}; floor estimated less built: median {Q(error, 0.5):F0} m, 10% {Q(error, 0.1):F0}, 90% {Q(error, 0.9):F0}; within 32 m {100.0 * error.Count(e => Math.Abs(e) <= 32) / Math.Max(1, error.Length):F0}%"));
        List<SystemRow> joined = [.. rows.Where(r => r.Drain >= 0)];
        if (joined.Count > 0)
        {
            log(FormattableString.Invariant($"  joined {joined.Count}: built floor above the drain median {Q(joined.Select(r => r.Drop), 0.5):F0} m, 10% {Q(joined.Select(r => r.Drop), 0.1):F0}, 90% {Q(joined.Select(r => r.Drop), 0.9):F0}, most {joined.Max(r => r.Drop):F0}; over {DeepDrainPlan.MostDropMetres:F0} m {joined.Count(r => r.Drop > DeepDrainPlan.MostDropMetres)}"));
            faults += joined.Count(r => r.Spring);
            log(FormattableString.Invariant($"  joined systems with a spring of their own (the drain takes their water; any is a fault): {joined.Count(r => r.Spring)}; in networks {joined.Count(r => r.Network is not null)} ({joined.Where(r => r.Network is not null).Select(r => r.Network).Distinct().Count()} networks)"));
            var perDrain = joined.GroupBy(r => r.Drain).Select(g => g.Where(r => r.Network is not null).Select(r => r.Network).Distinct().Count() + g.Count(r => r.Network is null)).ToList();
            log(FormattableString.Invariant($"  networks or lone systems a drain joins: median {Q(perDrain.Select(p => (double)p), 0.5):F0}, most {perDrain.Max()}; drains joining only one {perDrain.Count(p => p < 2)}"));
        }

        StringBuilder table = new("system\tstyle\tlevels\tx\tz\tfloor\testimated\tspring\tnetwork\tdrain\tdrop\n");
        foreach (SystemRow r in rows)
        {
            table.AppendLine(string.Join('\t', r.Id, r.Style, r.Levels, N(r.X), N(r.Z), N(r.Floor), N(r.Estimated), r.Spring ? 1 : 0, r.Network ?? "", r.Drain, N(r.Drop)));
        }

        File.WriteAllText(Path.Combine(folder, "systems.tsv"), table.ToString());
        return faults;
    }

    /// <summary>The field's rasters for the map: ground, drain level and gathered limestone, little-endian float32.</summary>
    private static void WriteRasters(DeepDrainField field, MapDrainage drainage, string folder)
    {
        int count = field.Grid.Count;
        float[] ground = new float[count];
        bool[] wet = new bool[count];
        for (int i = 0; i < count; i++) ground[i] = drainage.ElevationAt(i);
        foreach (Reach reach in drainage.Network.Reaches)
        {
            foreach (int node in reach.Nodes) wet[node] = !drainage.Dry(node);
        }

        void Write(string name, float[] values)
        {
            byte[] bytes = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            File.WriteAllBytes(Path.Combine(folder, name), bytes);
        }

        Write("ground.f32", ground);
        Write("level.f32", field.Level);
        Write("gathered.f32", field.Gathered);
        File.WriteAllBytes(Path.Combine(folder, "river.u8"), [.. wet.Select(w => w ? (byte)1 : (byte)0)]);
        File.WriteAllText(Path.Combine(folder, "grid.json"), FormattableString.Invariant($"{{\"side\": {field.Grid.Side}, \"spacing\": {field.Grid.Spacing}, \"radius\": {field.Grid.Radius}, \"conduit_km2\": {field.Recipe.ConduitSquareKilometres}, \"cover\": {field.Recipe.CoverMetres}}}"));
    }

    private static double Q(IEnumerable<double> values, double q)
    {
        double[] sorted = [.. values.Where(double.IsFinite).OrderBy(v => v)];
        return sorted.Length == 0 ? double.NaN : sorted[Math.Clamp((int)(q * (sorted.Length - 1)), 0, sorted.Length - 1)];
    }

    private static string N(double value, int digits = 1) =>
        double.IsFinite(value) ? Math.Round(value, digits).ToString(CultureInfo.InvariantCulture) : "";
}
