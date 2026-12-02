using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// The ruin canyons' gate points (#11286, #11287): each with its buried city, its depth, the burial cover over the city's old
/// ground there, how far it stands from the city's centre, and whether a cave system already takes it (#11249). Plan only.
/// </summary>
internal static class RuinGateCensus
{
    internal static int Run(TerrainRecipe recipe, WorldMap map, string output, Action<string> log)
    {
        if (recipe.Regions is not MapRegions regions || recipe.Underground is not PlannedUnderground underground)
        {
            log("ruin gates: this world has no regions or no planned underground");
            return 1;
        }

        IReadOnlyList<BuriedCity> cities = regions.Drainage.RuinPlan.Cities;
        UndergroundPlanner planner = underground.Planner;
        IReadOnlyList<CanyonGate> gates = planner.Gates;
        JsonArray rows = [];
        int ruin = 0, toCave = 0;
        Dictionary<int, int> perCity = [];
        for (int g = 0; g < gates.Count; g++)
        {
            CanyonGate gate = gates[g];
            if (gate.Source != CanyonSource.Ruin) continue;
            ruin++;
            BuriedCity? city = cities.MinBy(c => Math.Sqrt(((c.X - gate.X) * (c.X - gate.X)) + ((c.Z - gate.Z) * (c.Z - gate.Z))));
            double fromCentre = city is null ? double.NaN : Math.Sqrt(((city.X - gate.X) * (city.X - gate.X)) + ((city.Z - gate.Z) * (city.Z - gate.Z)));
            CanyonPoint point = regions.Canyons.Canyons[gate.Canyon].Points.MinBy(p => ((p.X - gate.X) * (p.X - gate.X)) + ((p.Z - gate.Z) * (p.Z - gate.Z)));
            string? cave = planner.GateCave(g);
            if (cave is not null) toCave++;
            if (city is not null) perCity[city.Id] = perCity.GetValueOrDefault(city.Id) + 1;
            rows.Add(new JsonObject
            {
                ["gate"] = g, ["canyon"] = gate.Canyon, ["city"] = city?.Id, ["x"] = Math.Round(gate.X, 1), ["z"] = Math.Round(gate.Z, 1),
                ["floor"] = Math.Round(gate.Floor, 1), ["depth"] = Math.Round(gate.Depth, 1), ["cover"] = Math.Round(point.Cover, 1),
                ["floorHalfWidth"] = Math.Round(point.FloorHalfWidth, 1), ["fromCentre"] = Math.Round(fromCentre, 0),
                ["centreShare"] = city is null ? null : Math.Round(fromCentre / city.Radius, 2), ["cave"] = cave,
            });
        }

        log(FormattableString.Invariant($"ruin gates: {ruin} on {cities.Count} cities, {toCave} open onto a cave"));
        foreach (BuriedCity city in cities)
        {
            log(FormattableString.Invariant($"  city {city.Id}: radius {city.Radius:F0} m, cover {city.Cover:F0} m, depth {city.Depth:F0} m, {perCity.GetValueOrDefault(city.Id)} gates"));
        }

        JsonObject result = new()
        {
            ["$comment"] = "Ruin canyons' gate points (#11286, #11287): city, depth, burial cover, distance from the city's centre, and the cave system that takes each (#11249).",
            ["generatorVersion"] = map.Configuration.GeneratorVersion,
            ["cities"] = new JsonArray([.. cities.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id, ["x"] = Math.Round(c.X, 1), ["z"] = Math.Round(c.Z, 1), ["radius"] = Math.Round(c.Radius, 0),
                ["cover"] = Math.Round(c.Cover, 1), ["depth"] = Math.Round(c.Depth, 1), ["gates"] = perCity.GetValueOrDefault(c.Id),
            })]),
            ["gates"] = rows,
        };
        Directory.CreateDirectory(output);
        string path = Path.Combine(output, "ruin-gates.json");
        File.WriteAllText(path, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        log($"wrote {path}");
        return 0;
    }
}
