using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// Where the crossings and settlements stand against the canyons (#11247): every settlement's pad and every crossing whose
/// anchor cell lies within reach of a canyon, each read against the canyon's cross-section (<see cref="CanyonProfile"/>):
/// on its floor, on its walls, on its rim (just past where the walls end) or on the apron beyond. Only the cells a canyon
/// reaches are decided, so a run is seconds to a few minutes, not a full export.
/// </summary>
internal static class CanyonCensus
{
    /// <summary>The rim band: this far past where a canyon's walls end counts as standing on its rim (m).</summary>
    internal const double RimBandMetres = 40;
    /// <summary>A town pad is read on a grid of this step (m), out to its reach.</summary>
    private const double PadStepMetres = 4;

    internal enum Standing { None, Apron, Rim, Wall, Floor }

    /// <summary>Where a point stands against the canyons, and the canyon there as the walked ground cuts it (held to the land beside it).</summary>
    internal static (Standing Standing, CanyonInfluence? Canyon) Classify(MapRegions regions, double x, double z)
    {
        if (regions.CanyonAt(x, z) is not CanyonInfluence canyon) return (Standing.None, null);
        double wallEnd = CanyonProfile.WallEnd(canyon);
        // A side of a canyon held low by its land (#11267) may be one climbable ledge: that is its rim, as the crossings read it.
        Standing standing = canyon.Distance <= canyon.FloorHalfWidth ? Standing.Floor
            : canyon.Distance < wallEnd && canyon.Depth > CrossingDistribution.ClimbableCanyonDepthMetres ? Standing.Wall
            : canyon.Distance < wallEnd ? Standing.Rim
            : canyon.Distance < wallEnd + RimBandMetres ? Standing.Rim
            : Standing.Apron;
        return (standing, canyon);
    }

    internal static int Run(TerrainRecipe recipe, WorldMap map, string output, int workers, Action<string> log)
    {
        MapRegions regions = MapRegions.For(map);
        MapCanyons canyons = regions.Canyons;
        log($"canyon census: {canyons.Canyons.Count} canyons");
        JsonObject result = new()
        {
            ["generatorVersion"] = map.Configuration.GeneratorVersion,
            ["canyons"] = canyons.Canyons.Count,
        };

        // Settlements: the seat and the worst standing anywhere on the pad.
        JsonArray settlements = [];
        foreach (Settlement settlement in Settlements.For(map))
        {
            TownGround ground = settlement.Ground;
            (Standing seat, CanyonInfluence? seatCanyon) = Classify(regions, ground.X, ground.Z);
            Standing worst = Standing.None;
            int floor = 0, wall = 0, cells = 0;
            for (double dz = -TownGround.ReachMetres; dz <= TownGround.ReachMetres; dz += PadStepMetres)
            for (double dx = -TownGround.ReachMetres; dx <= TownGround.ReachMetres; dx += PadStepMetres)
            {
                double x = ground.X + dx, z = ground.Z + dz;
                if (ground.Weight(x, z) <= 0) continue;
                cells++;
                Standing here = Classify(regions, x, z).Standing;
                if (here > worst) worst = here;
                if (here == Standing.Floor) floor++;
                if (here == Standing.Wall) wall++;
            }

            settlements.Add(new JsonObject
            {
                ["name"] = settlement.Name, ["kind"] = settlement.Kind.ToString(), ["x"] = Math.Round(ground.X), ["z"] = Math.Round(ground.Z),
                ["seat"] = seat.ToString(), ["worst"] = worst.ToString(), ["padFloorShare"] = cells == 0 ? 0 : Math.Round(floor / (double)cells, 3),
                ["padWallShare"] = cells == 0 ? 0 : Math.Round(wall / (double)cells, 3), ["canyonDepth"] = seatCanyon is CanyonInfluence c ? Math.Round(c.Depth) : null,
            });
            log($"  {settlement.Kind} {settlement.Name} at ({ground.X:F0}, {ground.Z:F0}): seat {seat}, pad worst {worst} (floor {floor}, wall {wall} of {cells})");
        }

        foreach (PlacedSite site in FrontierBound.For(map)?.Sites ?? [])
        {
            (Standing seat, _) = Classify(regions, site.X, site.Z);
            settlements.Add(new JsonObject { ["name"] = site.Name, ["kind"] = site.Kind, ["x"] = Math.Round(site.X), ["z"] = Math.Round(site.Z), ["seat"] = seat.ToString(), ["worst"] = seat.ToString() });
            log($"  site {site.Kind} {site.Name}: {seat}");
        }

        result["settlements"] = settlements;
        // The canyons themselves, so the CMS draws the census over the canyons it was taken against: x, z, depth per point.
        result["canyonLines"] = new JsonArray([.. canyons.Canyons.Select(canyon => (JsonNode)new JsonObject
        {
            ["source"] = canyon.Source.ToString(),
            ["points"] = new JsonArray([.. canyon.Points.SelectMany(p => new JsonNode?[] { Math.Round(p.X), Math.Round(p.Z), Math.Round(p.Depth) })]),
        })]);

        // Crossings: every anchor cell a canyon's cut reaches, decided as the game decides it.
        long cell = PoiConstants.CellSize;
        HashSet<(long, long)> wanted = [];
        foreach (Canyon canyon in canyons.Canyons)
        {
            for (int s = 0; s + 1 < canyon.Points.Length; s++)
            {
                CanyonPoint a = canyon.Points[s], b = canyon.Points[s + 1];
                double reach = Math.Max(Reach(a), Reach(b)) + RimBandMetres;
                for (long cz = GridMath.FloorDivide((long)Math.Floor(Math.Min(a.Z, b.Z) - reach), cell); cz <= GridMath.FloorDivide((long)Math.Ceiling(Math.Max(a.Z, b.Z) + reach), cell); cz++)
                for (long cx = GridMath.FloorDivide((long)Math.Floor(Math.Min(a.X, b.X) - reach), cell); cx <= GridMath.FloorDivide((long)Math.Ceiling(Math.Max(a.X, b.X) + reach), cell); cx++)
                    wanted.Add((cx, cz));
            }
        }

        log($"  {wanted.Count} anchor cells within a canyon's walls and rim");
        ConcurrentBag<JsonObject> found = [];
        Parallel.ForEach(wanted, new ParallelOptions { MaxDegreeOfParallelism = workers }, key =>
        {
            if (recipe.Crossings.SiteAt(key.Item1, key.Item2) is not CrossingSite site) return;
            double midX = (site.FromX + site.ToX) / 2.0, midZ = (site.FromZ + site.ToZ) / 2.0;
            (Standing mid, CanyonInfluence? canyon) = Classify(regions, midX, midZ);
            Standing near = Classify(regions, site.FromX, site.FromZ).Standing, far = Classify(regions, site.ToX, site.ToZ).Standing;
            if (mid == Standing.None && near == Standing.None && far == Standing.None) return;
            found.Add(new JsonObject
            {
                ["id"] = site.Id, ["x"] = Math.Round(midX), ["z"] = Math.Round(midZ), ["style"] = site.Style.ToString(),
                ["from"] = new JsonArray(site.FromX, site.FromZ), ["to"] = new JsonArray(site.ToX, site.ToZ),
                ["span"] = Math.Round(site.SpanMetres, 1), ["deckY"] = site.DeckY, ["mid"] = mid.ToString(), ["near"] = near.ToString(), ["far"] = far.ToString(),
                ["canyonDepth"] = canyon is CanyonInfluence c ? Math.Round(c.Depth) : null, ["case"] = Case(site, mid, near, far, canyon),
                ["rimSpan"] = canyon is CanyonInfluence r ? Math.Round(2 * CanyonProfile.WallEnd(r)) : null,
            });
        });

        JsonObject[] crossings = [.. found.OrderBy(c => c["id"]!.GetValue<string>(), StringComparer.Ordinal)];
        JsonObject counts = [];
        foreach (IGrouping<string, JsonObject> group in crossings.GroupBy(c => c["case"]!.GetValue<string>()).OrderBy(g => g.Key, StringComparer.Ordinal))
            counts[group.Key] = group.Count();
        result["crossingCounts"] = counts;
        result["crossings"] = new JsonArray([.. crossings]);
        log($"  crossings touching a canyon: {crossings.Length} ({string.Join(", ", counts.Select(kv => $"{kv.Key} {kv.Value}"))})");
        foreach (JsonObject crossing in crossings.Where(c => c["case"]!.GetValue<string>() is not ("rim" or "apron")))
            log(FormattableString.Invariant($"    {crossing["id"]} at ({crossing["x"]}, {crossing["z"]}) {crossing["style"]} span {crossing["span"]} m: mid {crossing["mid"]}, banks {crossing["near"]}/{crossing["far"]}, canyon {crossing["canyonDepth"]} m deep, rim to rim {crossing["rimSpan"]} m"));

        Directory.CreateDirectory(output);
        string file = Path.Combine(output, "canyon-census.json");
        File.WriteAllText(file, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        log($"wrote {file}");
        return 0;
    }

    /// <summary>
    /// A crossing's case: a rim bridge (over a canyon, abutments on its rims), a bridge on a deep canyon's floor (no way up), one
    /// on a shallow canyon's floor (its walls one climbable ledge), one with an abutment on a wall, or one on the rim or the apron.
    /// </summary>
    private static string Case(CrossingSite site, Standing mid, Standing near, Standing far, CanyonInfluence? canyon)
    {
        Standing banks = near > far ? near : far;
        if (site.Style == CrossingStyle.CanyonBridge) return banks >= Standing.Wall ? "rim-bridge-on-wall" : "rim-bridge";
        if (banks == Standing.Wall) return "wall";
        if (mid == Standing.Floor || banks == Standing.Floor)
            return canyon is CanyonInfluence c && c.Depth <= CrossingDistribution.ClimbableCanyonDepthMetres ? "floor-shallow" : "floor-deep";
        return (mid > banks ? mid : banks) == Standing.Rim ? "rim" : "apron";
    }

    private static double Reach(CanyonPoint point) => CanyonProfile.WallEnd(new CanyonInfluence(0, point.Floor, point.Depth, point.FloorHalfWidth, point.Rock));
}
