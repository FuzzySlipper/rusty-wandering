using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// The buried ancient towers' interiors (#11254) for the census and the CMS: each tower's plan on the walked ground (its tiers,
/// ways down, cache and gate), its walk check, and the mountain's section along the gate's heading,
/// written as towers.json into the export folder.
/// </summary>
internal static class TowerExport
{
    /// <summary>The section runs this far behind the tower (away from the gate's face) and this far out past it.</summary>
    private const double SectionBehindMetres = 20_000, SectionOutMetres = 20_000;

    /// <summary>The section is sampled this often along its line, on the continent's smooth ground.</summary>
    private const double SectionStepMetres = 100;

    /// <param name="plan">The game's underground plan (#11260): each tower's underway is planned as the walking session plans it.</param>
    /// <param name="fresh">
    /// A fresh plan of the same world (R11260-2): each underway's target system is asked of it before anything else, so the census
    /// shows the target holds the underway's port whatever is asked first.
    /// </param>
    internal static int Run(WorldMap map, Func<double, double, double> walkedGround, string output, Action<string> log, PlannedUnderground? plan = null,
        Func<PlannedUnderground>? fresh = null)
    {
        UndergroundPlanner underground = new(map, UndergroundPlan.Preset(PlannedUnderground.Level), walkedGround);
        IReadOnlyList<TowerInterior> towers = TowerInteriors.Plan(map, walkedGround);
        JsonArray rows = [];
        bool passes = true;
        foreach (TowerInterior tower in towers)
        {
            TowerWalk walk = TowerInteriors.Walk(tower);
            passes &= walk.Passes(tower);
            int naturalInColumn = TowerInteriors.NaturalBoxesInColumn(tower, underground);
            passes &= naturalInColumn == 0;
            Dictionary<TowerTierState, int> states = tower.Tiers.GroupBy(t => t.State).ToDictionary(g => g.Key, g => g.Count());
            int shaftLinks = tower.Links.Count(l => l.Kind == TowerLinkKind.Shaft), stairLinks = tower.Links.Count(l => l.Kind == TowerLinkKind.Stair);
            int dropLinks = tower.Links.Count(l => l.Kind == TowerLinkKind.Drop);
            log(string.Create(CultureInfo.InvariantCulture,
                $"{tower.Id} {tower.Crown.Name}: summit {tower.SummitY:F0} m, ground floor {tower.GroundFloorY:F0} m ({tower.BuriedMetres:F0} m below the land at {tower.LandY:F0} m), descent {tower.DescentMetres:F0} m in {tower.Tiers.Count} tiers ({tower.Tiers.Count * TowerInteriors.StoreysPerTier} storeys); "
                + $"tiers {string.Join(", ", states.OrderBy(p => p.Key).Select(p => $"{p.Key.ToString().ToLowerInvariant()} {p.Value}"))}; lobbies {tower.Tiers.Count(t => t.Role == TowerTierRole.Lobby)}; "
                + $"ways down: {stairLinks} stair, {shaftLinks} shaft, {dropLinks} drop; cheapest descent {walk.StairCrossings} stair, {walk.ShaftCrossings} shaft, {walk.Drops} drop; climbs back {(walk.ClimbsBack ? "yes" : "no")}; "
                + $"gate {tower.Gate.Face}; natural boxes in the column {naturalInColumn}; walk {(walk.Passes(tower) ? "passes" : "FAILS")}"));
            JsonObject row = Tower(tower, walk, naturalInColumn, map);
            // The tower's underway (#11260): where it comes out, how long it is, and whether it reaches a network.
            if (plan?.Towers.FirstOrDefault(p => p.Tower.Crown.Index == tower.Crown.Index) is PlannedUnderground.PlacedTower placed)
            {
                long underwayStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                TowerUnderway? way = plan.Underway(placed).Way;
                double underwayMs = System.Diagnostics.Stopwatch.GetElapsedTime(underwayStarted).TotalMilliseconds;
                // Whether it reaches a network (the plan does not build networks to choose; the census asks after).
                bool toNetwork = way is not null && plan.Planner.Site(way.SystemId) is UndergroundSite target && plan.Planner.SystemAt(target)?.NetworkId is not null;
                row["underway"] = way is null ? null : new JsonObject
                {
                    ["system"] = way.SystemId, ["box"] = way.BoxIndex, ["face"] = way.Face.ToString(), ["toNetwork"] = toNetwork, ["drain"] = way.Drain,
                    ["lengthMetres"] = way.LengthMetres,
                    ["start"] = new JsonArray(Math.Round(way.Start.X), Math.Round(way.Start.Y), Math.Round(way.Start.Z)),
                    ["exit"] = new JsonArray(Math.Round(way.Exit.X), Math.Round(way.Exit.Y), Math.Round(way.Exit.Z)),
                    ["approach"] = new JsonArray(Math.Round(way.Approach.X), Math.Round(way.Approach.Y), Math.Round(way.Approach.Z)),
                    ["port"] = new JsonArray(Math.Round(way.Port.X), Math.Round(way.Port.Y), Math.Round(way.Port.Z)),
                    ["planMs"] = Math.Round(underwayMs),
                };
                log(way is null
                    ? $"  {tower.Id} underway: none within {TowerUnderways.ReachMetres / 1000:F0} km under cover ({underwayMs:F0} ms)"
                    : way.Drain >= 0
                        ? string.Create(CultureInfo.InvariantCulture, $"  {tower.Id} underway: {way.LengthMetres / 1000:F1} km to deep drain {way.Drain} (no system met), from {way.Start.Y:F0} m to {way.Port.Y:F0} m ({underwayMs:F0} ms)")
                        : string.Create(CultureInfo.InvariantCulture, $"  {tower.Id} underway: {way.LengthMetres / 1000:F1} km to {way.SystemId} box {way.BoxIndex} ({(toNetwork ? "networked" : "on its own")}), from {way.Start.Y:F0} m to {way.Port.Y:F0} m ({underwayMs:F0} ms)"));
                // Its target asked first of a fresh plan, before the underway itself (R11260-2): it still has the underway's port. A
                // drain (#11290) is the world's plan, the same however asked, and has no port.
                if (way is { Drain: < 0 } && fresh is not null)
                {
                    long askedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    PlannedUnderground.Placed? targetFirst = fresh().System(way.SystemId);
                    // The port (a trunk end from the tower) and its passage (a tendril), as many as the plan asked underway first has.
                    int passages = plan.System(way.SystemId)?.Boxes[way.BoxIndex].Tendrils.Count ?? -1;
                    bool ported = targetFirst is not null && targetFirst.System.Trunks.Any(t => t.OtherSystem == tower.Id && t.BoxIndex == way.BoxIndex)
                        && targetFirst.Boxes[way.BoxIndex].Tendrils.Count == passages;
                    passes &= ported;
                    row["underway"]!["targetAskedFirstHasPort"] = ported;
                    log(string.Create(CultureInfo.InvariantCulture,
                        $"  {tower.Id} underway's target asked first of a fresh plan: {(ported ? "has its port and passage" : "MISSING its port")} ({System.Diagnostics.Stopwatch.GetElapsedTime(askedAt).TotalMilliseconds:F0} ms)"));
                }
            }

            rows.Add(row);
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

    private static JsonObject Tower(TowerInterior tower, TowerWalk walk, int naturalInColumn, WorldMap map)
    {
        TowerGate gate = tower.Gate;
        (int nx, int nz) = PlannedCaves.Outward(gate.Face);
        double reach = SectionOutMetres;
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
