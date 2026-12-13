using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// Every sink the drainage keeps leads into a cave (#11330 R11330-1). The rules on made-up sinks: sinks crowding one another
/// seat one system between them and each of the rest has a seated one within the systems' separation; a stream sinks only where
/// a system can be seated. And on the golden seed: the two sinks that stand nearest each other, and two that share a lattice
/// cell of the plan where the world has such a pair, each end in a swallet mouth of a built system, at the sink itself.
/// </summary>
internal static class SinkChecks
{
    private const ulong GoldenSeed = 19;
    private const int GoldenSize = MapScale.DefaultContinentalSize;

    internal static bool Check(Action<string> log, TerrainRecipe? sharedRecipe = null)
    {
        bool seats = CheckSeats(log);
        bool streams = CheckSeatableStreams(log);
        bool golden = CheckGoldenPairs(log, sharedRecipe);
        return seats && streams && golden;
    }

    /// <summary>Two sinks in one cell, a third within the separation and a fourth well clear: two seats, and no sink left alone.</summary>
    private static bool CheckSeats(Action<string> log)
    {
        const double separation = 560;
        RiverChannelPoint[] sinks =
        [
            new(1000, 1000, 50, 1, 1, 0, 0, 0), new(1040, 1010, 50, 1, 1, 0, 1, 1), new(1390, 1000, 48, 1, 1, 0, 2, 2), new(3000, 1000, 40, 1, 1, 0, 3, 3),
        ];
        // The third ranks highest, so it seats and the pair in one cell both give way to it.
        bool[] seated = UndergroundPlan.SeatSinks(sinks, [10.2, 10.1, 10.9, 10.0], separation);
        bool counted = seated.SequenceEqual([false, false, true, true]);
        bool covered = Enumerable.Range(0, sinks.Length).All(i => seated[i] || Enumerable.Range(0, sinks.Length).Any(j =>
            seated[j] && Math.Sqrt(((sinks[i].X - sinks[j].X) * (sinks[i].X - sinks[j].X)) + ((sinks[i].Z - sinks[j].Z) * (sinks[i].Z - sinks[j].Z))) < separation));
        // By index where ranks tie: the first of an equal pair seats.
        bool tie = UndergroundPlan.SeatSinks(sinks[..2], [10.0, 10.0], separation).SequenceEqual([true, false]);
        bool ok = counted && covered && tie;
        log($"{(ok ? "ok" : "FAILED")}: sink seats (two sinks in one cell and a third within the separation seat one system between them, a fourth clear of them its own; every unseated sink has a seat within reach: {covered}; ties go to the lower index: {tie})");
        return ok;
    }

    /// <summary>One stream down a line of nodes over strong limestone: it sinks where a system can be seated and runs on where none can.</summary>
    private static bool CheckSeatableStreams(Action<string> log)
    {
        MapGrid grid = new(8, 250, 1000);
        int[] path = [.. Enumerable.Range(0, 8)];
        (bool[] Dry, IReadOnlyList<KarstStreamEnd> Sinks, IReadOnlyList<KarstStreamEnd> Risings) Find(Func<double, double, bool> seatable) =>
            KarstStreams.Find(grid, [path], _ => 0.1, node => 100 - node, node => node >= 3 && node <= 6, _ => false, seatable);
        var open = Find((_, _) => true);
        var shut = Find((_, _) => false);
        bool sinks = open.Sinks.Count == 1 && open.Risings.Count == 1 && open.Sinks[0].Above == 2 && open.Sinks[0].Below == 3 && open.Dry.Count(d => d) == 4;
        bool runs = shut.Sinks.Count == 0 && shut.Risings.Count == 0 && !shut.Dry.Any(d => d);
        bool ok = sinks && runs;
        log($"{(ok ? "ok" : "FAILED")}: a stream sinks only where a system can be seated (seatable: {open.Sinks.Count} sink, {open.Dry.Count(d => d)} dry nodes; not seatable: {shut.Sinks.Count} sinks, {shut.Dry.Count(d => d)} dry nodes)");
        return ok;
    }

    /// <summary>The golden seed's closest pair of sinks, and a pair in one lattice cell if it has one: each ends in a built system's swallet mouth.</summary>
    private static bool CheckGoldenPairs(Action<string> log, TerrainRecipe? sharedRecipe = null)
    {
        TerrainRecipe recipe = sharedRecipe ?? new TerrainConfiguration(GoldenSeed, GoldenSize).CreateRecipe(EngineTerrainDraws.Shared, WorldMapGenerator.Generate(new TerrainConfiguration(GoldenSeed, GoldenSize)));
        UndergroundPlanner planner = recipe.Underground.Planner;
        IReadOnlyList<RiverChannelPoint> sinks = planner.Sinks;
        double spacing = planner.Coarseness.SiteSpacingMetres;
        (int A, int B, double Distance)? closest = null, sameCell = null;
        for (int a = 0; a < sinks.Count; a++)
        for (int b = a + 1; b < sinks.Count; b++)
        {
            double d = Math.Sqrt(((sinks[a].X - sinks[b].X) * (sinks[a].X - sinks[b].X)) + ((sinks[a].Z - sinks[b].Z) * (sinks[a].Z - sinks[b].Z)));
            if (closest is not { } near || d < near.Distance) closest = (a, b, d);
            if (sameCell is null && Math.Floor(sinks[a].X / spacing) == Math.Floor(sinks[b].X / spacing) && Math.Floor(sinks[a].Z / spacing) == Math.Floor(sinks[b].Z / spacing)) sameCell = (a, b, d);
        }

        if (closest is not { } pair)
        {
            log("FAILED: the golden seed has fewer than two sinks");
            return false;
        }

        int[] asked = [pair.A, pair.B, .. sameCell is { } shared ? new[] { shared.A, shared.B } : []];
        bool ok = true;
        List<string> said = [];
        foreach (int sink in asked.Distinct())
        {
            (bool held, string what) = Account(planner, sink);
            ok &= held;
            said.Add($"sink {sink} {what}");
        }

        ok &= pair.Distance < planner.Coarseness.MinSystemSeparationMetres;
        log($"{(ok ? "ok" : "FAILED")}: sinks that crowd each other each lead into a cave (closest pair {pair.Distance:F0} m apart{(sameCell is { } s ? $", a pair in one cell {s.Distance:F0} m apart" : ", no pair shares a cell")}: {string.Join("; ", said)})");
        return ok;
    }

    /// <summary>Whether a sink ends in a swallet mouth of a built system at the sink itself, and how.</summary>
    internal static (bool Held, string What) Account(UndergroundPlanner planner, int sink)
    {
        RiverChannelPoint at = planner.Sinks[sink];
        if (planner.ConnectionOf(sink) is not SinkConnection connection) return (false, "has no cave within reach");
        if (planner.Site(connection.SystemId) is not UndergroundSite site || planner.SystemAt(site) is not UndergroundSystem system) return (false, $"names {connection.SystemId}, which is not built");
        UndergroundMouth? mouth = system.Mouths.FirstOrDefault(m => m.Sink == sink);
        if (mouth is null) return (false, $"has no mouth on {system.Id}");
        // A mouth's place is rounded to a tenth of a metre.
        if (Math.Abs(mouth.WorldX - at.X) > 0.11 || Math.Abs(mouth.WorldZ - at.Z) > 0.11) return (false, $"opens {Math.Abs(mouth.WorldX - at.X):F1}, {Math.Abs(mouth.WorldZ - at.Z):F1} m from its water's end on {system.Id}");
        return (true, connection.Passage is null ? $"is {system.Id}'s own sinkhole" : $"runs {mouth.TendrilMetres:F0} m to box {mouth.BoxIndex} of {system.Id}");
    }
}
