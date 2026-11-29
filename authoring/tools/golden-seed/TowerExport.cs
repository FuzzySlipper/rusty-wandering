using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// The buried ancient towers' interiors (#11254) for the census and the CMS: each tower's plan on the walked ground (its tiers,
/// ways down, cache and gate), its walk check, and the mountain's section along the gate's heading out to the gate's target,
/// written as towers.json into the export folder.
/// </summary>
internal static class TowerExport
{
    /// <summary>The section runs this far behind the tower (away from the gate) and this far past the gate's target.</summary>
    private const double SectionBehindMetres = 20_000, SectionPastMetres = 4_000;

    /// <summary>The section is sampled this often along its line, on the continent's smooth ground.</summary>
    private const double SectionStepMetres = 100;

    /// <summary>With no target, the section runs this far out past the tower.</summary>
    private const double SectionNoTargetMetres = 20_000;

    internal static int Run(WorldMap map, Func<double, double, double> walkedGround, string output, Action<string> log)
    {
        UndergroundPlanner underground = new(map, UndergroundPlan.Preset(PlannedUnderground.Level), walkedGround);
        IReadOnlyList<TowerInterior> towers = TowerInteriors.Plan(map, walkedGround, underground);
        JsonArray rows = [];
        bool passes = true;
        foreach (TowerInterior tower in towers)
        {
            TowerWalk walk = TowerInteriors.Walk(tower);
            passes &= walk.Passes(tower);
            int naturalInColumn = NaturalBoxesInColumn(tower, underground);
            passes &= naturalInColumn == 0;
            Dictionary<TowerTierState, int> states = tower.Tiers.GroupBy(t => t.State).ToDictionary(g => g.Key, g => g.Count());
            int shaftLinks = tower.Links.Count(l => l.Kind == TowerLinkKind.Shaft), stairLinks = tower.Links.Count(l => l.Kind == TowerLinkKind.Stair);
            int dropLinks = tower.Links.Count(l => l.Kind == TowerLinkKind.Drop);
            log(string.Create(CultureInfo.InvariantCulture,
                $"{tower.Id} {tower.Crown.Name}: summit {tower.SummitY:F0} m, ground floor {tower.GroundFloorY:F0} m ({tower.BuriedMetres:F0} m below the land at {tower.LandY:F0} m), descent {tower.DescentMetres:F0} m in {tower.Tiers.Count} tiers ({tower.Tiers.Count * TowerInteriors.StoreysPerTier} storeys); "
                + $"tiers {string.Join(", ", states.OrderBy(p => p.Key).Select(p => $"{p.Key.ToString().ToLowerInvariant()} {p.Value}"))}; lobbies {tower.Tiers.Count(t => t.Role == TowerTierRole.Lobby)}; "
                + $"ways down: {stairLinks} stair, {shaftLinks} shaft, {dropLinks} drop; cheapest descent {walk.StairCrossings} stair, {walk.ShaftCrossings} shaft, {walk.Drops} drop; climbs back {(walk.ClimbsBack ? "yes" : "no")}; "
                + $"gate {tower.Gate.Face} to {(tower.Gate.TargetSystemId is null ? "nothing" : $"{tower.Gate.TargetSystemId} box {tower.Gate.TargetBox} at {tower.Gate.TargetDistance:F0} m")}; natural boxes in the column {naturalInColumn}; walk {(walk.Passes(tower) ? "passes" : "FAILS")}"));
            rows.Add(Tower(tower, walk, naturalInColumn, map));
        }

        Directory.CreateDirectory(output);
        JsonObject document = new()
        {
            ["$comment"] = "Buried ancient tower interiors (#11254), from golden-seed towers: each tower's plan on the walked ground, its walk check and its mountain's section along the gate's heading.",
            ["seed"] = map.Configuration.Seed,
            ["tierMetres"] = TowerInteriors.TierMetres,
            ["columnMetres"] = TowerInteriors.ColumnMetres,
            ["storeyMetres"] = TowerInteriors.StoreyMetres,
            ["storeysPerTier"] = TowerInteriors.StoreysPerTier,
            ["towers"] = rows,
        };
        File.WriteAllText(Path.Combine(output, "towers.json"), document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        log($"towers: {towers.Count} written to {Path.Combine(output, "towers.json")}; every walk {(passes ? "passes" : "does NOT pass")}");
        return passes ? 0 : 1;
    }

    /// <summary>Natural cave boxes that reach into a tower's column: none may (the tower's interior is its own).</summary>
    internal static int NaturalBoxesInColumn(TowerInterior tower, UndergroundPlanner underground)
    {
        int found = 0;
        double x0 = tower.OriginX, x1 = tower.OriginX + TowerInteriors.ColumnMetres, z0 = tower.OriginZ, z1 = tower.OriginZ + TowerInteriors.ColumnMetres;
        double y0 = tower.Tiers[0].OriginY, y1 = tower.Tiers[^1].TopY;
        foreach (UndergroundSite site in underground.SitesNear(tower.CentreX, tower.CentreZ, UndergroundPlan.ReachMetres(underground.Coarseness) + TowerInteriors.ColumnMetres))
        {
            if (underground.SystemAt(site) is not UndergroundSystem system) continue;
            found += system.Boxes.Count(b => b.OriginX < x1 && b.OriginX + (b.ChunksX * 16) > x0 && b.OriginZ < z1 && b.OriginZ + (b.ChunksZ * 16) > z0
                && b.OriginY < y1 && b.TopY > y0);
        }

        return found;
    }

    private static JsonObject Tower(TowerInterior tower, TowerWalk walk, int naturalInColumn, WorldMap map)
    {
        TowerGate gate = tower.Gate;
        (int nx, int nz) = PlannedCaves.Outward(gate.Face);
        double reach = gate.TargetSystemId is null ? SectionNoTargetMetres : gate.TargetDistance + SectionPastMetres;
        JsonArray section = [];
        for (double s = -SectionBehindMetres; s <= reach; s += SectionStepMetres)
        {
            section.Add(Math.Round(map.Sample(tower.CentreX + (nx * s), tower.CentreZ + (nz * s)).Elevation, 1));
        }

        return new JsonObject
        {
            ["id"] = tower.Id,
            ["index"] = tower.Crown.Index,
            ["name"] = tower.Crown.Name,
            ["crown"] = new JsonArray(Math.Round(tower.Crown.X), Math.Round(tower.Crown.Z), Math.Round(tower.Crown.Elevation)),
            ["origin"] = new JsonArray(tower.OriginX, tower.OriginZ),
            ["summitY"] = Math.Round(tower.SummitY, 1),
            ["landY"] = Math.Round(tower.LandY, 1),
            ["groundFloorY"] = Math.Round(tower.GroundFloorY, 1),
            ["buriedMetres"] = Math.Round(tower.BuriedMetres, 1),
            ["descentMetres"] = Math.Round(tower.DescentMetres, 1),
            ["baseRadiusMetres"] = Math.Round(tower.Crown.BaseRadiusMetres),
            ["tiers"] = new JsonArray([.. tower.Tiers.Select(t => (JsonNode)new JsonObject
            {
                ["index"] = t.Index,
                ["originY"] = t.OriginY,
                ["role"] = t.Role.ToString().ToLowerInvariant(),
                ["state"] = t.State.ToString().ToLowerInvariant(),
                ["life"] = t.Life.ToString().ToLowerInvariant(),
                ["floorsStanding"] = t.FloorsStanding,
                ["fill"] = Math.Round(t.FillShare, 2),
                ["breachFace"] = t.BreachFace?.ToString(),
            })]),
            ["links"] = new JsonArray([.. tower.Links.Select(l => (JsonNode)new JsonObject
            {
                ["upper"] = l.Upper,
                ["kind"] = l.Kind.ToString().ToLowerInvariant(),
                ["shaft"] = l.Shaft,
                ["u"] = l.U,
                ["v"] = l.V,
            })]),
            ["cache"] = new JsonObject { ["x"] = tower.Cache.X, ["y"] = tower.Cache.Y, ["z"] = tower.Cache.Z, ["rarity"] = tower.Cache.Rarity.ToString().ToLowerInvariant() },
            ["gate"] = new JsonObject
            {
                ["x"] = gate.X,
                ["y"] = gate.Y,
                ["z"] = gate.Z,
                ["face"] = gate.Face.ToString(),
                ["targetSystem"] = gate.TargetSystemId,
                ["targetBox"] = gate.TargetBox,
                ["target"] = gate.TargetSystemId is null ? null : new JsonArray(Math.Round(gate.TargetX), Math.Round(gate.TargetY), Math.Round(gate.TargetZ)),
                ["targetDistance"] = Math.Round(gate.TargetDistance),
            },
            ["walk"] = new JsonObject
            {
                ["passes"] = walk.Passes(tower),
                ["groundReached"] = walk.GroundReached,
                ["tiersReached"] = walk.TiersReached,
                ["stairs"] = walk.StairCrossings,
                ["shafts"] = walk.ShaftCrossings,
                ["drops"] = walk.Drops,
                ["climbsBack"] = walk.ClimbsBack,
            },
            ["naturalBoxesInColumn"] = naturalInColumn,
            ["section"] = new JsonObject { ["start"] = -SectionBehindMetres, ["step"] = SectionStepMetres, ["heading"] = new JsonArray(nx, nz), ["ground"] = section },
        };
    }
}
