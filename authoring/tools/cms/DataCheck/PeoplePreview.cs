using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The people census preview (#11637): runs the product's own <see cref="TownPopulation.Resolve"/> over every settlement in
/// the golden-seed export (<c>places.json</c>, <c>drainage.json</c>, and <c>towns/index.json</c> + per-town exports when
/// present), returning world totals, role/shading/tradition breakdowns, and per-settlement households and residents for Studio.
/// </summary>
internal static class PeoplePreview
{
    private const int TrunkPointStride = 4;

    internal static string Run(TownContent townContent, TownCulture culture, PeopleCatalog people, string golden)
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(golden, "manifest.json")));
        JsonElement worldEl = manifest.RootElement.GetProperty("world");
        ulong worldSeed = worldEl.TryGetProperty("seed", out JsonElement seedEl) && seedEl.ValueKind == JsonValueKind.Number
            ? unchecked((ulong)seedEl.GetInt64())
            : 19UL;

        using JsonDocument drainage = JsonDocument.Parse(File.ReadAllText(Path.Combine(golden, "drainage.json")));
        JsonElement[] reaches = [.. drainage.RootElement.GetProperty("reaches").EnumerateArray()];
        int[] downstream = [.. reaches.Select(reach => reach.TryGetProperty("downstream", out JsonElement d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : -1)];
        double[] catchment = [.. reaches.Select(reach => reach.GetProperty("catchmentKm2").GetDouble())];
        string[] reachKeys = [.. reaches.Select(reach => reach.GetProperty("key").GetString() ?? "")];

        // Load exported stood town dimensions when golden-seed towns/ exists so grid sizes and inland flags match the game exactly.
        Dictionary<string, TownExportMeta> townMeta = ReadExportedTownMeta(golden);

        using JsonDocument places = JsonDocument.Parse(File.ReadAllText(Path.Combine(golden, "places.json")));
        JsonArray settlementsJson = [];
        Dictionary<string, int> roleTotals = new(StringComparer.Ordinal);
        Dictionary<string, int> shadingTotals = new(StringComparer.Ordinal);
        Dictionary<string, int> traditionTotals = new(StringComparer.Ordinal);
        Dictionary<string, (int Settlements, int People, int Households)> kindTotals = new(StringComparer.Ordinal);
        int totalPeople = 0, totalHouseholds = 0, totalPosts = 0, filledPosts = 0;

        foreach (JsonElement place in places.RootElement.GetProperty("settlements").EnumerateArray())
        {
            if (!Enum.TryParse(place.GetProperty("kind").GetString(), out SettlementKind kind)) continue;
            string key = place.GetProperty("key").GetString()!;
            string name = place.GetProperty("name").GetString()!;
            double x = place.GetProperty("x").GetDouble(), z = place.GetProperty("z").GetDouble();
            int reach = place.TryGetProperty("reach", out JsonElement r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : -1;
            SettlementReason reason = place.TryGetProperty("reason", out JsonElement re) && re.ValueKind == JsonValueKind.String
                && Enum.TryParse(re.GetString(), out SettlementReason parsedReason)
                    ? parsedReason
                    : SettlementReason.Mouth;
            bool capital = place.TryGetProperty("capital", out JsonElement cap) && cap.ValueKind == JsonValueKind.True;
            bool farmed = place.TryGetProperty("farmed", out JsonElement frm) && frm.ValueKind == JsonValueKind.True;
            string valley = TownCulture.Valley(reach, k => downstream[k], k => catchment[k], k => reachKeys[k], reaches.Length, x, z);

            TownGround ground = BuildGround(kind, key, x, z, townMeta.GetValueOrDefault(key));
            Settlement settlement = new(name, kind, x, z, reach, reason, 0)
            {
                Capital = capital,
                Farmed = farmed,
                Ground = ground,
                Walked = townMeta.ContainsKey(key),
            };

            TownPlan? plan = TownPlanner.For(settlement, townContent);
            if (plan is null)
            {
                // Hold or settlements without a laid block library yet still appear with zero resolved residents.
                var kSum = kindTotals.GetValueOrDefault(kind.ToString());
                kindTotals[kind.ToString()] = (kSum.Settlements + 1, kSum.People, kSum.Households);
                settlementsJson.Add(new JsonObject
                {
                    ["key"] = key,
                    ["name"] = name,
                    ["kind"] = kind.ToString(),
                    ["x"] = x,
                    ["z"] = z,
                    ["valley"] = valley,
                    ["wealth"] = TownWealth.Of(settlement, TownPlanner.Hash(key)).ToString(),
                    ["fortune"] = TownWealth.FortuneOf(settlement, TownPlanner.Hash(key)).ToString(),
                    ["planSource"] = "none",
                    ["peopleCount"] = 0,
                    ["householdCount"] = 0,
                    ["workpostCount"] = 0,
                    ["filledWorkposts"] = 0,
                    ["roles"] = new JsonObject(),
                    ["shadings"] = new JsonObject(),
                    ["traditions"] = new JsonObject(),
                    ["households"] = new JsonArray(),
                    ["people"] = new JsonArray(),
                });
                continue;
            }

            TownRoster roster = TownPopulation.Resolve(worldSeed, settlement, plan, townContent, valley, culture, people);
            totalPeople += roster.People.Count;
            totalHouseholds += roster.Households.Count;
            totalPosts += roster.WorkPosts.Count;
            int filled = roster.WorkPosts.Count(p => p.AssigneeId is not null);
            filledPosts += filled;

            var kindSum = kindTotals.GetValueOrDefault(kind.ToString());
            kindTotals[kind.ToString()] = (kindSum.Settlements + 1, kindSum.People + roster.People.Count, kindSum.Households + roster.Households.Count);

            Dictionary<string, int> localRoles = new(StringComparer.Ordinal);
            Dictionary<string, int> localShadings = new(StringComparer.Ordinal);
            Dictionary<string, int> localTraditions = new(StringComparer.Ordinal);
            foreach (PersonRecord person in roster.People)
            {
                localRoles[person.RoleId] = localRoles.GetValueOrDefault(person.RoleId) + 1;
                roleTotals[person.RoleId] = roleTotals.GetValueOrDefault(person.RoleId) + 1;
                localShadings[person.Shading] = localShadings.GetValueOrDefault(person.Shading) + 1;
                shadingTotals[person.Shading] = shadingTotals.GetValueOrDefault(person.Shading) + 1;
                localTraditions[person.TraditionId] = localTraditions.GetValueOrDefault(person.TraditionId) + 1;
                traditionTotals[person.TraditionId] = traditionTotals.GetValueOrDefault(person.TraditionId) + 1;
            }

            settlementsJson.Add(new JsonObject
            {
                ["key"] = key,
                ["name"] = name,
                ["kind"] = kind.ToString(),
                ["x"] = x,
                ["z"] = z,
                ["valley"] = valley,
                ["wealth"] = roster.Wealth.ToString(),
                ["fortune"] = roster.Fortune.ToString(),
                ["planSource"] = plan.Source,
                ["peopleCount"] = roster.People.Count,
                ["householdCount"] = roster.Households.Count,
                ["workpostCount"] = roster.WorkPosts.Count,
                ["filledWorkposts"] = filled,
                ["roles"] = OrderedCounts(localRoles),
                ["shadings"] = OrderedCounts(localShadings),
                ["traditions"] = OrderedCounts(localTraditions),
                ["households"] = new JsonArray([.. roster.Households.Select(h => (JsonNode)new JsonObject
                {
                    ["id"] = h.Id,
                    ["home"] = h.Home.Key,
                    ["container"] = h.Home.ContainerKey,
                    ["kind"] = h.Kind.ToString(),
                    ["surname"] = h.Surname,
                    ["shading"] = h.Shading,
                    ["tradition"] = h.TraditionId,
                    ["members"] = h.Members.Length,
                })]),
                ["people"] = new JsonArray([.. roster.People.Select(p => (JsonNode)new JsonObject
                {
                    ["id"] = p.Id.ShortHex,
                    ["slot"] = p.SlotKey,
                    ["name"] = p.FullName,
                    ["gender"] = p.Gender.ToString().ToLowerInvariant(),
                    ["ageBand"] = PeopleCatalog.AgeBandName(p.AgeBand),
                    ["role"] = p.RoleId,
                    ["schedule"] = p.ScheduleId,
                    ["shading"] = p.Shading,
                    ["tradition"] = p.TraditionId,
                    ["wealth"] = p.Wealth.ToString(),
                    ["home"] = p.Home.Key,
                    ["work"] = p.Work?.Key,
                    ["lookProfile"] = p.Look.ProfileId,
                    ["palette"] = p.Look.PaletteId,
                    ["accentColour"] = p.Look.AccentColour,
                    ["traits"] = new JsonArray([.. p.TraitTags.Select(t => (JsonNode)t)]),
                })]),
            });
        }

        JsonArray trunks = [];
        for (int k = 0; k < reaches.Length; k++)
        {
            if (catchment[k] < TownCulture.TrunkCatchmentKm2) continue;
            double[] points = [.. reaches[k].GetProperty("points").EnumerateArray().Select(p => p.GetDouble())];
            JsonArray kept = [];
            for (int p = 0; p + 1 < points.Length; p += 2 * TrunkPointStride) { kept.Add(points[p]); kept.Add(points[p + 1]); }
            kept.Add(points[^2]);
            kept.Add(points[^1]);
            trunks.Add(kept);
        }

        JsonObject result = new()
        {
            ["world"] = new JsonObject
            {
                ["seed"] = worldEl.TryGetProperty("seed", out JsonElement s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : (long)worldSeed,
                ["generatorVersion"] = worldEl.TryGetProperty("generatorVersion", out JsonElement gv) && gv.ValueKind == JsonValueKind.Number ? gv.GetInt32() : null,
                ["radius"] = worldEl.TryGetProperty("radius", out JsonElement rad) && rad.ValueKind == JsonValueKind.Number ? rad.GetDouble() : null,
            },
            ["totals"] = new JsonObject
            {
                ["settlements"] = settlementsJson.Count,
                ["people"] = totalPeople,
                ["households"] = totalHouseholds,
                ["workposts"] = totalPosts,
                ["filledWorkposts"] = filledPosts,
            },
            ["kinds"] = new JsonObject(kindTotals.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)new JsonObject
            {
                ["settlements"] = kv.Value.Settlements,
                ["people"] = kv.Value.People,
                ["households"] = kv.Value.Households,
            }))),
            ["roles"] = OrderedCounts(roleTotals),
            ["shadings"] = OrderedCounts(shadingTotals),
            ["traditions"] = OrderedCounts(traditionTotals),
            ["roleDefs"] = new JsonArray([.. people.Roles.Values.OrderBy(r => r.Id, StringComparer.Ordinal).Select(r => (JsonNode)new JsonObject
            {
                ["id"] = r.Id,
                ["name"] = r.Name,
                ["schedule"] = r.ScheduleId,
                ["placed"] = r.Placed,
                ["count"] = roleTotals.GetValueOrDefault(r.Id),
            })]),
            ["settlements"] = settlementsJson,
            ["trunks"] = trunks,
        };

        return result.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static JsonObject OrderedCounts(Dictionary<string, int> map) =>
        new(map.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)));

    private static TownGround BuildGround(SettlementKind kind, string key, double x, double z, TownExportMeta? meta)
    {
        TownGround baseGround = TownGround.Stood(kind, key, x, z, 1, 0, GenerationConstants.WaterLevel + TownGround.QuayMetres);
        if (meta is null) return baseGround;
        return baseGround with
        {
            Grid = TownGround.Unlevelled(meta.Columns, meta.Rows, baseGround.Height),
            Inland = meta.Inland,
        };
    }

    private static Dictionary<string, TownExportMeta> ReadExportedTownMeta(string golden)
    {
        Dictionary<string, TownExportMeta> result = new(StringComparer.Ordinal);
        string indexPath = Path.Combine(golden, "towns", "index.json");
        if (!File.Exists(indexPath)) return result;

        using JsonDocument index = JsonDocument.Parse(File.ReadAllText(indexPath));
        foreach (JsonElement entry in index.RootElement.GetProperty("towns").EnumerateArray())
        {
            string key = entry.GetProperty("key").GetString()!;
            int columns = entry.GetProperty("columns").GetInt32();
            int rows = entry.GetProperty("rows").GetInt32();
            bool inland = false;
            if (entry.TryGetProperty("slug", out JsonElement slugEl) && slugEl.ValueKind == JsonValueKind.String)
            {
                string detailPath = Path.Combine(golden, "towns", slugEl.GetString() + ".json");
                if (File.Exists(detailPath))
                {
                    using JsonDocument detail = JsonDocument.Parse(File.ReadAllText(detailPath));
                    inland = detail.RootElement.TryGetProperty("inland", out JsonElement inEl) && inEl.ValueKind == JsonValueKind.True;
                }
            }

            result[key] = new TownExportMeta(columns, rows, inland);
        }

        return result;
    }

    private sealed record TownExportMeta(int Columns, int Rows, bool Inland);
}
