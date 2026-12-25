using System.Globalization;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Land;

namespace GoldenSeed;

/// <summary>
/// The settled land's census (#11425): every settlement kind on the continent, against its design target, with why each stands
/// where it does, how far from what it gathers about, the closest any two keep, and whether the land is settled as designed: in
/// pockets, mostly in the river west, none in the frontier, the neck, the high country or on a tower's flanks.
/// </summary>
internal static class SettlementCensus
{
    private const int Pixels = 1100;

    /// <summary>How many paths nearest the start the census names a walkable point on (#11454).</summary>
    private const int WalkedSamples = 6;

    /// <summary>The area density from which a place counts as in the densest settled country.</summary>
    private const double DenseCountry = 0.9;

    /// <summary>
    /// The settlement types (#11482): the capital, which kinds are farmed, how far the hamlets stand back from the navigable rivers
    /// and whether a path reaches them, every town on fresh water with farmsteads about it, and the trading posts unfarmed, on a
    /// river or lake or at a trail's end.
    /// </summary>
    private static void Types(WorldMap map, MapDrainage drainage, Settlement[] places, TrailNetwork? trails, Action<string> log, Func<double, string> km)
    {
        Waterways network = drainage.Network;
        MapGrid grid = MapSteps.Of(network.Grid);
        double Distance(Settlement a, Settlement b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));
        log($"  types: capital {string.Join(", ", places.Where(p => p.Capital).Select(p => $"{p.Kind} {p.Name}").DefaultIfEmpty("none"))}; farmed "
            + string.Join(", ", SettledLand.Order.Select(kind => $"{places.Count(p => p.Kind == kind && p.Farmed)} of {places.Count(p => p.Kind == kind)} {kind}")));
        log($"    ports: {string.Join(", ", places.Where(p => p.Kind == SettlementKind.Port).Select(p => $"{p.Name} {(p.Farmed ? "farmed" : "unfarmed")}"))}");
        int[] water = [.. network.Reaches.Where(r => r.Class >= Navigability.Canoe).SelectMany(r => r.Nodes).Concat(network.Lakes.SelectMany(l => l.Nodes)).Distinct()];
        double[] back = [.. places.Where(p => p.Kind == SettlementKind.Hamlet)
            .Select(p => water.Min(n => Math.Sqrt(Math.Pow(grid.X(n) - p.X, 2) + Math.Pow(grid.Z(n) - p.Z, 2)))).Order()];
        int pathed = trails is null ? 0 : places.Count(p => p.Kind == SettlementKind.Hamlet && trails.Places.ContainsKey(p.Key) && trails.Arms(trails.Places[p.Key]) > 0);
        if (back.Length > 0)
            log(FormattableString.Invariant($"    hamlets: from a canoe river or lake {km(back[0])}-{km(back[^1])} km, median {km(back[back.Length / 2])} km; {pathed} of {back.Length} reached by a path"));
        Settlement[] towns = [.. places.Where(p => p.Kind == SettlementKind.Town)];
        int fresh = towns.Count(t => t.Reach < 0 || !SettledLand.OnSaltWater(map, network, network.Reaches[t.Reach]));
        int[] farmsteads = [.. towns.Select(t => places.Count(p => p.Kind == SettlementKind.Farmstead && p.Parent == t.Name)).Order()];
        if (towns.Length > 0)
            log($"    towns: {fresh} of {towns.Length} on fresh water, {towns.Count(t => t.Farmed)} farmed; farmsteads about each {farmsteads[0]}-{farmsteads[^1]}, median {farmsteads[farmsteads.Length / 2]}");
        Settlement[] posts = [.. places.Where(p => p.Kind == SettlementKind.TradingPost)];
        int onWater = posts.Count(p => p.Reason is SettlementReason.HeadPastTowns or SettlementReason.FarShore);
        int trailEnd = trails is null ? 0 : posts.Count(p => trails.Places.ContainsKey(p.Key) && trails.Arms(trails.Places[p.Key]) > 0);
        int farmedNear = posts.Count(p => places.Any(q => q.Kind == SettlementKind.Farmstead && q.Parent == p.Name));
        log($"    trading posts: {posts.Count(p => p.Farmed)} of {posts.Length} farmed, {farmedNear} with farmsteads; {onWater} on a river or lake, {trailEnd} at a trail's end; nearest port or town {km(posts.Select(p => places.Where(q => Settlement.IsTown(q.Kind)).Min(q => Distance(p, q))).DefaultIfEmpty(0).Min())} km at the least");
    }

    /// <param name="picture">A PPM to draw the land, the settlement field and every place to; null draws none.</param>
    internal static int Run(WorldMap map, Action<string> log, string? picture = null)
    {
        ulong seed = map.Configuration.Seed;
        ContinentDesign? design = ContinentDesign.For(map.Configuration.Size);
        MapDrainage drainage = MapRegions.For(map).Drainage;
        if (SettlementField.For(map, design, drainage) is not SettlementField field || design is null)
        {
            log($"settlements: seed {seed}: the design asks for no settled land");
            return 1;
        }

        double radius = map.Radius;
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Settlement[] places = [.. SettledLand.All(map)];
        double layMs = clock.Elapsed.TotalMilliseconds;
        string Km(double metres) => (metres / 1000).ToString("F1", CultureInfo.InvariantCulture);
        double Distance(Settlement a, Settlement b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));
        log(FormattableString.Invariant($"settlements: seed {seed}: {places.Length} places"));
        foreach (SettlementKind kind in SettledLand.Order)
        {
            Settlement[] ofKind = [.. places.Where(p => p.Kind == kind)];
            int target = field.Design.Of(kind)?.Count ?? 0;
            string reasons = string.Join(", ", ofKind.GroupBy(p => p.Reason).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key}"));
            double closest = double.MaxValue;
            foreach (Settlement a in ofKind)
                foreach (Settlement b in places)
                    if (!ReferenceEquals(a, b) && SettledLand.Rank(b.Kind) <= SettledLand.Rank(kind)) closest = Math.Min(closest, Distance(a, b) / SettledLand.Spacing(field.Design, kind, b.Kind));
            string gathered = "";
            if (SettledLand.GathersAbout(kind).Length > 0 && ofKind.Length > 0)
            {
                double[] from = [.. ofKind.Select(p => places.Where(q => SettledLand.GathersAbout(kind).Contains(q.Kind)).Min(q => Distance(p, q))).Order()];
                gathered = FormattableString.Invariant($"; from what it gathers about {Km(from[0])}-{Km(from[^1])} km, median {Km(from[from.Length / 2])} km");
            }

            double[] fields = [.. ofKind.Select(p => p.Field).Order()];
            string fieldSpread = fields.Length == 0 ? "" : FormattableString.Invariant($"; field {fields[0]:F2}-{fields[^1]:F2}, median {fields[fields.Length / 2]:F2}");
            log(FormattableString.Invariant($"  {kind}: {ofKind.Length} of {target} ({reasons}){fieldSpread}{gathered}; closest spacing {(closest == double.MaxValue ? "-" : closest.ToString("F2", CultureInfo.InvariantCulture))}x its least"));
        }

        Settlement[] settled = [.. places.Where(p => p.Kind != SettlementKind.Hold)];
        int dense = settled.Count(p => field.Density(p.X, p.Z, p.Kind) >= DenseCountry);
        int west = settled.Count(p => p.X < 0);
        int empty = settled.Count(p => field.Density(p.X, p.Z, p.Kind) <= 0);
        int forbidden = settled.Count(p => design.BeyondFrontier(p.X / radius, p.Z / radius) || design.InNeck(p.X / radius, p.Z / radius));
        int high = settled.Count(p => drainage.GroundAt(p.X, p.Z) > field.Design.HighestGroundMetres);
        log(FormattableString.Invariant($"  clustering: {dense} of {settled.Length} in the densest country (area density {DenseCountry:F1}+), {west} west of the middle; {empty} where the areas give none, {forbidden} in the frontier or neck, {high} above {field.Design.HighestGroundMetres:F0} m"));
        foreach (Settlement place in places)
            log(FormattableString.Invariant($"    {place.Kind} {place.Name} at ({place.X / 1000:F1}, {place.Z / 1000:F1}) km, {place.Reason}{(place.Parent is null ? "" : $" about {place.Parent}")}, field {place.Field:F2}{(place.Farmed ? ", farmed" : "")}{(place.Capital ? ", the capital" : "")}"));

        TrailNetwork? trails = SettledLand.Trails(map);
        Types(map, drainage, places, trails, log, Km);
        if (trails is not null) Trails(SettledLand.Country(map).Paths!, drainage, places, field.Design.Trails!, log, Km);
        // What the trails cost (#11454): the settled land laid again with them and without.
        clock.Restart();
        SettledLand.Lay(map, design, drainage, Settlements.For(map));
        double withTrails = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        SettledLand.Lay(map, design with { Settlements = field.Design with { Trails = null } }, drainage, Settlements.For(map));
        double without = clock.Elapsed.TotalMilliseconds;
        log(FormattableString.Invariant($"  laid in {layMs / 1000:F1} s with the seated towns; again {withTrails / 1000:F1} s, {without / 1000:F1} s without trails"));

        if (picture is not null) Draw(map, field, places, trails, picture);
        return 0;
    }

    /// <summary>
    /// The trails' census (#11454): whether every port, town and village is reached and all are joined, the routes' lengths and
    /// crossings, how far the routes merge, and the crossroads.
    /// </summary>
    private static void Trails(TrailPaths paths, MapDrainage drainage, Settlement[] places, DesignTrails design, Action<string> log, Func<double, string> km)
    {
        TrailNetwork trails = paths.Network;
        Settlement[] reached = [.. places.Where(p => p.Kind is SettlementKind.Port or SettlementKind.Town or SettlementKind.Village)];
        Settlement start = reached.First();
        HashSet<int> joined = trails.Places.TryGetValue(start.Key, out int from) ? trails.JoinedTo(from) : [];
        int anchored = reached.Count(p => trails.Places.ContainsKey(p.Key));
        Settlement[] apart = [.. reached.Where(p => !trails.Places.TryGetValue(p.Key, out int n) || !joined.Contains(n))];
        log($"  trails: {trails.Routes.Count} routes; {anchored} of {reached.Length} ports, towns and villages anchored, {reached.Length - apart.Length} joined to {start.Name}"
            + (apart.Length == 0 ? "" : $"; apart: {string.Join(", ", apart.Select(p => p.Name))}"));
        double[] lengths = [.. trails.Routes.Select(r => r.Length).Order()];
        if (lengths.Length > 0)
            log(FormattableString.Invariant($"    route lengths {km(lengths[0])}-{km(lengths[^1])} km, median {km(lengths[lengths.Length / 2])} km, {km(lengths.Sum())} km in all"));
        LandGrid grid = trails.Grid;
        double laidLength = trails.Steps.Sum(e => Math.Sqrt(((grid.X(e.A) - grid.X(e.B)) * (grid.X(e.A) - grid.X(e.B))) + ((grid.Z(e.A) - grid.Z(e.B)) * (grid.Z(e.A) - grid.Z(e.B)))));
        int shared = trails.Steps.Count(e => e.Uses > 1), busiest = trails.Steps.Select(e => e.Uses).DefaultIfEmpty().Max();
        log(FormattableString.Invariant($"    merging: {km(laidLength)} km of trail on the ground for {km(lengths.Sum())} km of routes; {shared} of {trails.Steps.Count()} edges carry more than one route, the busiest {busiest}"));
        log(FormattableString.Invariant($"    crossings: {trails.Routes.Sum(r => r.Streams)} streams, {trails.Routes.Sum(r => r.Fords)} fords, {trails.Routes.Sum(r => r.Wades)} wades, {trails.Routes.Sum(r => r.Bridges)} bridges; {trails.Routes.Sum(r => r.Nodes.Count(node => TrailRules.InCanyon(drainage, design, trails.Grid.X(node), trails.Grid.Z(node))))} canyon nodes"));
        IReadOnlyList<int> crossroads = trails.Crossroads(design.CrossroadsArms);
        int villages = places.Count(p => p.Reason == SettlementReason.Crossroads);
        log(FormattableString.Invariant($"    crossroads: {crossroads.Count} nodes where {design.CrossroadsArms}+ arms meet ({crossroads.Count(node => trails.Arms(node) >= 4)} of 4+); {villages} crossroads villages of {design.CrossroadsVillages} sought"));
        // Where to see them on foot: the middle of each of the paths nearest the start, for a teleport.
        foreach ((int uses, (double X, double Z)[] points) in paths.Paths.OrderBy(p => Math.Abs(p.Points[p.Points.Length / 2].X - start.X) + Math.Abs(p.Points[p.Points.Length / 2].Z - start.Z)).Take(WalkedSamples))
            log(FormattableString.Invariant($"    walked path of {uses} routes, {points.Length} points: its middle at {points[points.Length / 2].X:F0}, {points[points.Length / 2].Z:F0}"));
        foreach (TrailRoute route in trails.Routes)
            log(FormattableString.Invariant($"    route {route.From} - {route.To}: {km(route.Length)} km, {route.Streams} streams, {route.Fords} fords, {route.Wades} wades, {route.Bridges} bridges"));
    }

    /// <summary>The land by height (grey, sea dark), the town's settlement field (green, brighter where denser) and every place, as a binary PPM.</summary>
    private static void Draw(WorldMap map, SettlementField field, IReadOnlyList<Settlement> places, TrailNetwork? trails, string path)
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
                byte g = (byte)Math.Clamp(60 + (e / 25), 60, 200);
                double value = field.At(grid.Nearest(x, z), SettlementKind.Village);
                (rgb[o], rgb[o + 1], rgb[o + 2]) = ((byte)(g * (1 - (0.5 * value))), (byte)Math.Min(255, g + (90 * value)), (byte)(g * (1 - (0.5 * value))));
            }
        });

        void Plot(double x, double z, (byte R, byte G, byte B) colour, int size)
        {
            int col = (int)((x + radius) / cell), row = (int)((z + radius) / cell);
            for (int dz = -size + 1; dz < size; dz++)
            for (int dx = -size + 1; dx < size; dx++)
            {
                int c = col + dx, w = row + dz;
                if (c < 0 || w < 0 || c >= Pixels || w >= Pixels) continue;
                int o = ((w * Pixels) + c) * 3;
                (rgb[o], rgb[o + 1], rgb[o + 2]) = colour;
            }
        }

        foreach (Reach reach in drainage.Network.Reaches)
        {
            if (reach.Flow < RiverShaping.Waterways.CanoeFlow) continue;
            foreach (int node in reach.Nodes) Plot(grid.X(node), grid.Z(node), (50, 90, 170), 1);
        }

        if (trails is not null)
            foreach ((int a, int b, int uses) in trails.Steps)
                for (int t = 0; t <= 4; t++)
                    Plot(grid.X(a) + ((grid.X(b) - grid.X(a)) * t / 4), grid.Z(a) + ((grid.Z(b) - grid.Z(a)) * t / 4), uses > 2 ? ((byte)120, (byte)60, (byte)20) : ((byte)170, (byte)110, (byte)60), uses > 2 ? 2 : 1);

        foreach (Settlement place in places.OrderByDescending(p => SettledLand.Rank(p.Kind)))
        {
            (int r, int g, int b, int size) = place.Kind switch
            {
                SettlementKind.Port => (255, 255, 255, 6),
                SettlementKind.Town => (230, 40, 40, 5),
                SettlementKind.Hold => (40, 220, 230, 5),
                SettlementKind.Village => (250, 150, 30, 4),
                SettlementKind.Hamlet => (250, 230, 60, 3),
                SettlementKind.Farmstead => (200, 255, 160, 2),
                _ => (230, 60, 230, 4),
            };
            Plot(place.X, place.Z, (0, 0, 0), size + 1);
            Plot(place.X, place.Z, ((byte)r, (byte)g, (byte)b), size);
        }

        using FileStream file = File.Create(path);
        file.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{Pixels} {Pixels}\n255\n"));
        file.Write(rgb);
    }
}
