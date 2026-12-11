using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The culture preview (#11565): the golden seed's settlements (<c>places.json</c>), each placed in its valley by the
/// product's rule over the exported drainage (<c>drainage.json</c>), with what <see cref="TownCulture"/> draws for a typical
/// spread of buildings there. The spread is the preview's own estimate of a settlement's homes, shops and institutions until
/// the town blocks carry culture slots; the draws are the product's.
/// </summary>
internal static class CulturePreview
{
    /// <summary>A settlement kind's preview spread: homes, shops and institutional buildings.</summary>
    private static (int Homes, int Shops, int Institutions) Spread(SettlementKind kind) => kind switch
    {
        SettlementKind.Port => (40, 8, 2),
        SettlementKind.Town => (20, 5, 1),
        SettlementKind.Hold => (6, 1, 1),
        SettlementKind.Village => (8, 2, 1),
        SettlementKind.Hamlet => (4, 1, 0),
        SettlementKind.TradingPost => (1, 2, 0),
        _ => (1, 0, 0),
    };

    /// <summary>How many of a town's slots share a block, for the neighbourhood draw.</summary>
    private const int SlotsPerBlock = 8;

    /// <summary>Every how many points a trunk river keeps for the preview map.</summary>
    private const int TrunkPointStride = 4;

    internal static string Run(TownCulture culture, string golden)
    {
        using JsonDocument drainage = JsonDocument.Parse(File.ReadAllText(Path.Combine(golden, "drainage.json")));
        JsonElement[] reaches = [.. drainage.RootElement.GetProperty("reaches").EnumerateArray()];
        int[] downstream = [.. reaches.Select(reach => reach.TryGetProperty("downstream", out JsonElement d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : -1)];
        double[] catchment = [.. reaches.Select(reach => reach.GetProperty("catchmentKm2").GetDouble())];
        string[] keys = [.. reaches.Select(reach => reach.GetProperty("key").GetString() ?? "")];
        // The export lists reaches by id; a reach's id is its index.
        for (int k = 0; k < reaches.Length; k++)
            if (reaches[k].GetProperty("id").GetInt32() != k) throw new InvalidDataException($"drainage.json lists reach {reaches[k].GetProperty("id").GetInt32()} at {k}.");

        using JsonDocument places = JsonDocument.Parse(File.ReadAllText(Path.Combine(golden, "places.json")));
        JsonArray settlements = [];
        Dictionary<string, (List<string> Members, double X, double Z)> valleys = [];
        Dictionary<string, Dictionary<string, int>> byKind = [];
        Dictionary<string, (int Slots, int LeeWide)> kinds = [];
        foreach (JsonElement place in places.RootElement.GetProperty("settlements").EnumerateArray())
        {
            if (!Enum.TryParse(place.GetProperty("kind").GetString(), out SettlementKind kind)) continue;
            string key = place.GetProperty("key").GetString()!;
            double x = place.GetProperty("x").GetDouble(), z = place.GetProperty("z").GetDouble();
            int reach = place.TryGetProperty("reach", out JsonElement r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : -1;
            string valley = TownCulture.Valley(reach, k => downstream[k], k => catchment[k], k => keys[k], reaches.Length, x, z);
            if (!valleys.TryGetValue(valley, out var entry)) valleys[valley] = entry = ([], 0, 0);
            entry.Members.Add(key);
            valleys[valley] = (entry.Members, entry.X + x, entry.Z + z);

            Dictionary<string, int> draws = [];
            int slots = 0, leeWide = 0;
            (int homes, int shops, int institutions) = Spread(kind);
            void Slot(CultureBuilding building, int index)
            {
                CultureTradition t = culture.Draw(kind, valley, $"{key}|block:{index / SlotsPerBlock}", $"{key}|{building}:{index}", building);
                draws[t.Id] = draws.GetValueOrDefault(t.Id) + 1;
                slots++;
                if (t.Scope == CultureScope.LeeWide) leeWide++;
                Dictionary<string, int> tally = byKind.TryGetValue(t.Id, out Dictionary<string, int>? existing) ? existing : byKind[t.Id] = [];
                tally[kind.ToString()] = tally.GetValueOrDefault(kind.ToString()) + 1;
            }

            for (int k = 0; k < homes; k++) Slot(CultureBuilding.Home, k);
            for (int k = 0; k < shops; k++) Slot(CultureBuilding.Shop, homes + k);
            for (int k = 0; k < institutions; k++) Slot(CultureBuilding.Institutional, homes + shops + k);
            (int Slots, int LeeWide) sum = kinds.GetValueOrDefault(kind.ToString());
            kinds[kind.ToString()] = (sum.Slots + slots, sum.LeeWide + leeWide);
            settlements.Add(new JsonObject
            {
                ["key"] = key, ["name"] = place.GetProperty("name").GetString(), ["kind"] = kind.ToString(), ["x"] = x, ["z"] = z, ["valley"] = valley,
                ["slots"] = slots, ["leeWide"] = leeWide,
                ["draws"] = new JsonObject(draws.OrderByDescending(d => d.Value).Select(d => KeyValuePair.Create(d.Key, (JsonNode?)d.Value))),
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
            ["trunkCatchmentKm2"] = TownCulture.TrunkCatchmentKm2,
            ["varietiesPerValley"] = TownCulture.VarietiesPerValley,
            ["traditions"] = new JsonArray([.. culture.All.Select(t => (JsonNode)new JsonObject
            {
                ["id"] = t.Id, ["name"] = t.Name, ["scope"] = t.Scope == CultureScope.LeeWide ? "lee-wide" : "regional", ["kind"] = t.Kind,
                ["status"] = t.Status, ["austere"] = t.Austere,
                ["byKind"] = new JsonObject((byKind.GetValueOrDefault(t.Id) ?? []).Select(d => KeyValuePair.Create(d.Key, (JsonNode?)d.Value))),
                ["valleys"] = valleys.Keys.Count(v => culture.VarietiesOf(v).Contains(t)),
            })]),
            ["kinds"] = new JsonObject(kinds.Select(k => KeyValuePair.Create(k.Key, (JsonNode?)new JsonObject { ["slots"] = k.Value.Slots, ["leeWide"] = k.Value.LeeWide }))),
            ["valleys"] = new JsonArray([.. valleys.Select(v => (JsonNode)new JsonObject
            {
                ["key"] = v.Key, ["settlements"] = v.Value.Members.Count, ["x"] = v.Value.X / v.Value.Members.Count, ["z"] = v.Value.Z / v.Value.Members.Count,
                ["varieties"] = new JsonArray([.. culture.VarietiesOf(v.Key).Select(t => (JsonNode)t.Id)]),
            })]),
            ["settlements"] = settlements,
            ["trunks"] = trunks,
        };
        return result.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}
