using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The culture preview (#11565, #11727): the golden seed's settlements (<c>places.json</c>), each placed in its valley by
/// the product's rule over the exported drainage (<c>drainage.json</c>), with what <see cref="TownCulture"/> draws across
/// each settlement's actual <see cref="TownPlan"/> building slots via <see cref="TownCulture.Classify"/> (falling back to a
/// synthetic spread only for settlement kinds without a laid block plan, such as mountain holds).
/// </summary>
internal static class CulturePreview
{
    /// <summary>Fallback spread (homes, shops, institutional buildings) when a settlement has no laid block plan (e.g. Hold).</summary>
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

    /// <summary>How many fallback slots share a block, for the neighbourhood draw.</summary>
    private const int SlotsPerBlock = 8;

    /// <summary>Every how many points a trunk river keeps for the preview map.</summary>
    private const int TrunkPointStride = 4;

    internal static string Run(TownCulture culture, string golden, TownContent? townContent = null)
    {
        GoldenValley goldenValley = GoldenValley.Load(golden);
        Dictionary<string, PeoplePreview.TownExportMeta> townMeta = townContent is not null
            ? PeoplePreview.ReadExportedTownMeta(golden)
            : new Dictionary<string, PeoplePreview.TownExportMeta>(StringComparer.Ordinal);

        using JsonDocument places = JsonDocument.Parse(File.ReadAllText(Path.Combine(golden, "places.json")));
        JsonArray settlements = [];
        Dictionary<string, (List<string> Members, double X, double Z, ValleyGeography Geography)> valleys = [];
        Dictionary<string, Dictionary<string, int>> byKind = [];
        Dictionary<string, (int Slots, int LeeWide, int Institutional)> kinds = [];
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
            (string valley, ValleyGeography geography) = goldenValley.Resolve(reach, x, z);
            string valleyShading = ValleyRegion.PrimaryShading(valley, geography);
            if (!valleys.TryGetValue(valley, out var entry)) valleys[valley] = entry = ([], 0, 0, geography);
            entry.Members.Add(key);
            valleys[valley] = (entry.Members, entry.X + x, entry.Z + z, entry.Geography);

            Dictionary<string, int> draws = [];
            int slots = 0, leeWide = 0, institutional = 0;
            void Record(CultureBuilding building, string blockKey, string slotKey)
            {
                CultureTradition t = culture.Draw(kind, valley, blockKey, slotKey, building, geography, valleyShading);
                draws[t.Id] = draws.GetValueOrDefault(t.Id) + 1;
                slots++;
                if (t.Scope == CultureScope.LeeWide) leeWide++;
                if (building == CultureBuilding.Institutional) institutional++;
                Dictionary<string, int> tally = byKind.TryGetValue(t.Id, out Dictionary<string, int>? existing) ? existing : byKind[t.Id] = [];
                tally[kind.ToString()] = tally.GetValueOrDefault(kind.ToString()) + 1;
            }

            TownPlan? plan = null;
            if (townContent is not null)
            {
                PeoplePreview.TownExportMeta? meta = townMeta.GetValueOrDefault(key);
                TownGround ground = PeoplePreview.BuildGround(kind, key, x, z, meta);
                Settlement settlement = new(name, kind, x, z, reach, reason, 0)
                {
                    Capital = capital,
                    Farmed = farmed,
                    Shading = valleyShading,
                    Ground = ground,
                    Walked = meta is not null,
                };
                plan = meta?.Cells is not null
                    ? TownPlanner.FromCells(settlement, townContent, meta.PlanSource, meta.Columns, meta.Rows, meta.Cells, meta.Arrival)
                        ?? TownPlanner.For(settlement, townContent)
                    : TownPlanner.For(settlement, townContent);
            }

            if (plan is not null && townContent is not null)
            {
                foreach ((int column, int row, PlanCell cell) in plan.All().OrderBy(item => item.Column).ThenBy(item => item.Row))
                {
                    TownBlock block = townContent.Variants[cell.Variant];
                    string blockKey = string.Create(CultureInfo.InvariantCulture, $"{key}|block:{column},{row}");
                    foreach (BlockBuilding building in block.Buildings.OrderBy(b => b.Slot, StringComparer.Ordinal))
                    {
                        if (building.Type == TownBlock.LotType) continue;
                        string slotKey = string.Create(CultureInfo.InvariantCulture, $"{key}|{column},{row}/{building.Slot}");
                        Record(TownCulture.Classify(building), blockKey, slotKey);
                    }
                }
            }
            else
            {
                (int homes, int shops, int institutions) = Spread(kind);
                for (int k = 0; k < homes; k++) Record(CultureBuilding.Home, $"{key}|block:{k / SlotsPerBlock}", $"{key}|Home:{k}");
                for (int k = 0; k < shops; k++) Record(CultureBuilding.Shop, $"{key}|block:{(homes + k) / SlotsPerBlock}", $"{key}|Shop:{homes + k}");
                for (int k = 0; k < institutions; k++) Record(CultureBuilding.Institutional, $"{key}|block:{(homes + shops + k) / SlotsPerBlock}", $"{key}|Institutional:{homes + shops + k}");
            }

            (int Slots, int LeeWide, int Institutional) sum = kinds.GetValueOrDefault(kind.ToString());
            kinds[kind.ToString()] = (sum.Slots + slots, sum.LeeWide + leeWide, sum.Institutional + institutional);
            settlements.Add(new JsonObject
            {
                ["key"] = key, ["name"] = name, ["kind"] = kind.ToString(), ["x"] = x, ["z"] = z, ["valley"] = valley,
                ["slots"] = slots, ["leeWide"] = leeWide, ["institutional"] = institutional,
                ["draws"] = new JsonObject(draws.OrderByDescending(d => d.Value).Select(d => KeyValuePair.Create(d.Key, (JsonNode?)d.Value))),
            });
        }

        JsonArray trunks = [];
        for (int k = 0; k < goldenValley.ReachCount; k++)
        {
            if (goldenValley.Catchment(k) < TownCulture.TrunkCatchmentKm2) continue;
            double[] points = goldenValley.Points(k);
            if (points.Length < 2) continue;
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
                ["affinities"] = new JsonArray([.. t.Affinities.Select(a => (JsonNode)a)]),
                ["byKind"] = new JsonObject((byKind.GetValueOrDefault(t.Id) ?? []).Select(d => KeyValuePair.Create(d.Key, (JsonNode?)d.Value))),
                ["valleys"] = valleys.Count(v => culture.VarietiesOf(v.Key, v.Value.Geography).Contains(t)),
            })]),
            ["kinds"] = new JsonObject(kinds.Select(k => KeyValuePair.Create(k.Key, (JsonNode?)new JsonObject
            {
                ["slots"] = k.Value.Slots, ["leeWide"] = k.Value.LeeWide, ["institutional"] = k.Value.Institutional,
            }))),
            ["valleys"] = new JsonArray([.. valleys.Select(v => (JsonNode)new JsonObject
            {
                ["key"] = v.Key, ["settlements"] = v.Value.Members.Count, ["x"] = v.Value.X / v.Value.Members.Count, ["z"] = v.Value.Z / v.Value.Members.Count,
                ["shading"] = ValleyRegion.PrimaryShading(v.Key, v.Value.Geography),
                ["geography"] = new JsonArray([.. ValleyRegion.ToTagNames(v.Value.Geography).Select(tag => (JsonNode)tag)]),
                ["varieties"] = new JsonArray([.. culture.VarietiesOf(v.Key, v.Value.Geography).Select(t => (JsonNode)t.Id)]),
            })]),
            ["settlements"] = settlements,
            ["trunks"] = trunks,
        };
        return result.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}
